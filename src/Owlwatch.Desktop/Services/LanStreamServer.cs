using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

/// <summary>
/// Kapalı Devre / LAN yayını için PIN korumalı yerel HTTP sunucusu (`/stream` MJPEG, `/frame` son JPEG, `/command`).
/// Aynı anda en fazla <see cref="MaxConcurrentViewers"/> izleyici kabul eder.
/// </summary>
public sealed class LanStreamServer : IDisposable
{
    public const int MaxConcurrentViewers = 5;
    private const long ViewerStaleMs = 15_000;
    private static readonly byte[] CrlfBytes = "\r\n"u8.ToArray();

    private readonly object _frameLock = new();
    private readonly object _viewerLock = new();
    private readonly ConcurrentDictionary<string, long> _viewers = new(StringComparer.Ordinal);
    private readonly List<TaskCompletionSource<bool>> _waiters = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _pin = "";
    private byte[]? _latestJpeg;
    private long _seq;
    private bool _flashOn;
    private string _mode = "hd";

    public bool IsRunning => _listener?.IsListening == true;
    public int ListeningPort { get; private set; }

    public event Action<int, IReadOnlyList<string>>? ViewersChanged;
    public event Action<string, JsonElement>? CommandReceived;

    public void Start(int port, string pin)
    {
        Stop();
        _pin = PinValidator.RequireValidPin(pin);
        ListeningPort = port;
        _seq = 0;
        _latestJpeg = null;
        lock (_viewerLock)
        {
            _viewers.Clear();
        }

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://+:{port}/");
        try
        {
            listener.Start();
        }
        catch (HttpListenerException)
        {
            // Fallback to localhost binding if URLACL is not granted for wildcard '+'.
            listener.Close();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
        }

        _listener = listener;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        _ = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
    }

    public void PublishFrame(byte[] jpegBytes, bool flashOn = false, string mode = "hd")
    {
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8 || jpegBytes[2] != 0xFF)
        {
            return;
        }

        List<TaskCompletionSource<bool>> toWake;
        lock (_frameLock)
        {
            _latestJpeg = jpegBytes;
            _seq++;
            _flashOn = flashOn;
            _mode = mode;
            toWake = new List<TaskCompletionSource<bool>>(_waiters);
            _waiters.Clear();
        }

        foreach (var tcs in toWake)
        {
            tcs.TrySetResult(true);
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;

        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;

        lock (_frameLock)
        {
            _latestJpeg = null;
            foreach (var tcs in _waiters)
            {
                tcs.TrySetResult(false);
            }
            _waiters.Clear();
        }

        lock (_viewerLock)
        {
            _viewers.Clear();
        }
        NotifyViewers();
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                HttpListenerContext ctx = await listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Keep accepting on transient client drops.
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        string? headerViewerId = ctx.Request.Headers["X-Owl-Viewer-Id"]?.Trim();
        string viewerKey = !string.IsNullOrWhiteSpace(headerViewerId)
            ? headerViewerId
            : (ctx.Request.RemoteEndPoint?.Address.ToString() ?? "unknown");

        try
        {
            string? providedPin = ctx.Request.Headers["X-Owl-Pin"] ?? ctx.Request.QueryString["pin"];
            if (!PinValidator.VerifyConstantTime(_pin, providedPin))
            {
                ctx.Response.StatusCode = 401;
                byte[] err = Encoding.UTF8.GetBytes("{\"error\":\"invalid_pin\"}");
                ctx.Response.ContentType = "application/json; charset=utf-8";
                await ctx.Response.OutputStream.WriteAsync(err, ct).ConfigureAwait(false);
                ctx.Response.Close();
                return;
            }

            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (path.Equals("/frame", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTrackViewer(viewerKey))
                {
                    await SendTooManyViewersAsync(ctx, ct).ConfigureAwait(false);
                    return;
                }
                await HandleFrameRequestAsync(ctx, ct).ConfigureAwait(false);
            }
            else if (path.Equals("/stream", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTrackViewer(viewerKey))
                {
                    await SendTooManyViewersAsync(ctx, ct).ConfigureAwait(false);
                    return;
                }
                await HandleMjpegStreamAsync(ctx, viewerKey, ct).ConfigureAwait(false);
            }
            else if (path.Equals("/command", StringComparison.OrdinalIgnoreCase) &&
                     ctx.Request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await HandleCommandRequestAsync(ctx, viewerKey, ct).ConfigureAwait(false);
            }
            else
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
            }
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static async Task SendTooManyViewersAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        ctx.Response.StatusCode = 429;
        byte[] payload = Encoding.UTF8.GetBytes($"{{\"error\":\"max_viewers_reached\",\"maxViewers\":{MaxConcurrentViewers}}}");
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = payload.Length;
        await ctx.Response.OutputStream.WriteAsync(payload, ct).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private async Task HandleFrameRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        long afterSeq = 0;
        if (long.TryParse(ctx.Request.QueryString["afterSeq"], out long parsed))
        {
            afterSeq = parsed;
        }

        bool wait = string.Equals(ctx.Request.QueryString["wait"], "1", StringComparison.Ordinal);
        (byte[]? frame, long seq, bool flash, string mode) = SnapshotFrame();

        if ((frame is null || seq <= afterSeq) && wait)
        {
            await WaitForNextFrameAsync(2000, ct).ConfigureAwait(false);
            (frame, seq, flash, mode) = SnapshotFrame();
        }

        if (frame is null || seq <= afterSeq)
        {
            ctx.Response.StatusCode = 204;
            ctx.Response.Close();
            return;
        }

        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "image/jpeg";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["X-Owl-Seq"] = seq.ToString();
        ctx.Response.Headers["X-Owl-Flash"] = flash ? "1" : "0";
        ctx.Response.Headers["X-Owl-Mode"] = mode;
        ctx.Response.ContentLength64 = frame.Length;
        await ctx.Response.OutputStream.WriteAsync(frame, ct).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private async Task HandleMjpegStreamAsync(HttpListenerContext ctx, string viewerKey, CancellationToken ct)
    {
        const string boundary = "owlwatchframe";
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = $"multipart/x-mixed-replace; boundary={boundary}";
        ctx.Response.Headers["Cache-Control"] = "no-store";

        long lastSentSeq = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                (byte[]? frame, long seq, _, _) = SnapshotFrame();
                if (frame is null || seq <= lastSentSeq)
                {
                    await WaitForNextFrameAsync(2000, ct).ConfigureAwait(false);
                    continue;
                }

                lastSentSeq = seq;
                TryTrackViewer(viewerKey);
                byte[] header = Encoding.ASCII.GetBytes(
                    $"--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                await ctx.Response.OutputStream.WriteAsync(header, ct).ConfigureAwait(false);
                await ctx.Response.OutputStream.WriteAsync(frame, ct).ConfigureAwait(false);
                await ctx.Response.OutputStream.WriteAsync(CrlfBytes, ct).ConfigureAwait(false);
                await ctx.Response.OutputStream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            RemoveViewer(viewerKey);
            try { ctx.Response.Close(); } catch { }
        }
    }

    private async Task HandleCommandRequestAsync(HttpListenerContext ctx, string viewerKey, CancellationToken ct)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        string body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        if (body.Length > 1024)
        {
            ctx.Response.StatusCode = 413;
            ctx.Response.Close();
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("type", out JsonElement typeProp))
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.Close();
            return;
        }

        string cmdType = (typeProp.GetString() ?? "").Trim().ToLowerInvariant();
        if (cmdType is not ("flash" or "disconnect" or "quality"))
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.Close();
            return;
        }

        if (cmdType == "disconnect")
        {
            RemoveViewer(viewerKey);
        }
        else if (!TryTrackViewer(viewerKey))
        {
            await SendTooManyViewersAsync(ctx, ct).ConfigureAwait(false);
            return;
        }

        CommandReceived?.Invoke(cmdType, doc.RootElement.Clone());
        byte[] ok = Encoding.UTF8.GetBytes("{\"ok\":true}");
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.OutputStream.WriteAsync(ok, ct).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private (byte[]? Frame, long Seq, bool Flash, string Mode) SnapshotFrame()
    {
        lock (_frameLock)
        {
            return (_latestJpeg, _seq, _flashOn, _mode);
        }
    }

    private async Task WaitForNextFrameAsync(int timeoutMs, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_frameLock)
        {
            _waiters.Add(tcs);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Timeout or cancellation.
        }
        finally
        {
            lock (_frameLock)
            {
                _waiters.Remove(tcs);
            }
        }
    }

    private bool TryTrackViewer(string viewerKey)
    {
        bool changed = false;
        lock (_viewerLock)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var kv in _viewers)
            {
                if (now - kv.Value > ViewerStaleMs)
                {
                    if (_viewers.TryRemove(kv.Key, out _))
                    {
                        changed = true;
                    }
                }
            }

            if (!_viewers.ContainsKey(viewerKey))
            {
                if (_viewers.Count >= MaxConcurrentViewers)
                {
                    if (changed)
                    {
                        NotifyViewers();
                    }
                    return false;
                }
                changed = true;
            }

            _viewers[viewerKey] = now;
        }

        if (changed)
        {
            NotifyViewers();
        }
        return true;
    }

    private void RemoveViewer(string viewerKey)
    {
        bool removed;
        lock (_viewerLock)
        {
            removed = _viewers.TryRemove(viewerKey, out _);
        }

        if (removed)
        {
            NotifyViewers();
        }
    }

    private void NotifyViewers()
    {
        var list = _viewers.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        ViewersChanged?.Invoke(list.Count, list);
    }

    public void Dispose() => Stop();
}
