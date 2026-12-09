using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed class LanStreamServer : IDisposable
{
    public const int MaxConcurrentViewers = 5;
    private const long ViewerStaleMs = 15_000;
    private static readonly byte[] CrlfBytes = "\r\n"u8.ToArray();

    private readonly object _frameLock = new();
    private readonly object _viewerLock = new();
    private readonly Dictionary<string, long> _viewers = new(StringComparer.Ordinal);

    private WebApplication? _server;
    private CancellationTokenSource? _cts;
    private string _pin = "";
    private volatile string? _broadcastId;
    private byte[]? _latestJpeg;
    private long _seq;
    private bool _flashOn;
    private string _mode = "hd";
    private TaskCompletionSource _nextFrame = NewFrameSignal();

    public bool IsRunning => _server is not null;
    public int ListeningPort { get; private set; }

    public event Action<int, IReadOnlyList<string>>? ViewersChanged;
    public event Action<string, JsonElement>? CommandReceived;

    public void Start(int port, string pin, string? broadcastId = null)
    {
        Stop();
        _pin = broadcastId is null ? PinValidator.RequireValidPin(pin) : LanBroadcastIdentity.RequirePassword(pin);
        _broadcastId = broadcastId;
        ListeningPort = port;
        _seq = 0;

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1024;
        });
        WebApplication server = builder.Build();
        var cts = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        server.Run(context => HandleRequestAsync(context, ct));
        try
        {
            server.StartAsync(ct).GetAwaiter().GetResult();
        }
        catch
        {
            cts.Dispose();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }

        _server = server;
        _cts = cts;
        _ = ExpireViewersAsync(ct);
    }

    public void SetBroadcastId(string broadcastId)
    {
        _broadcastId = broadcastId;
    }

    public void PublishFrame(byte[] jpegBytes, bool flashOn = false, string mode = "hd")
    {
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8 || jpegBytes[2] != 0xFF)
            return;

        lock (_viewerLock)
        {
            if (_broadcastId is not null && _viewers.Count == 0) return;

            lock (_frameLock)
            {
                _latestJpeg = jpegBytes;
                _seq++;
                _flashOn = flashOn;
                _mode = mode;
                _nextFrame.TrySetResult();
                _nextFrame = NewFrameSignal();
            }
        }
    }

    public void Stop()
    {
        WebApplication? server = _server;
        _server = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (server is not null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                server.StopAsync(timeout.Token).GetAwaiter().GetResult();
            }
            finally
            {
                server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        lock (_viewerLock)
        {
            _viewers.Clear();
            NotifyViewersLocked();
        }
        lock (_frameLock)
        {
            _latestJpeg = null;
            _nextFrame.TrySetResult();
            _nextFrame = NewFrameSignal();
        }
    }

    private async Task HandleRequestAsync(HttpContext ctx, CancellationToken serverToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, serverToken);
        CancellationToken ct = cancellation.Token;
        string? headerViewerId = ctx.Request.Headers["X-Owl-Viewer-Id"].FirstOrDefault()?.Trim();
        string viewerKey = !string.IsNullOrWhiteSpace(headerViewerId)
            ? headerViewerId
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        string? requestedId = ctx.Request.Headers[LanBroadcastIdentity.IdHeader].FirstOrDefault();
        string? activeId = _broadcastId;
        if (requestedId is not null && requestedId != activeId)
        {
            ctx.Response.StatusCode = LanBroadcastIdentity.IdMismatch;
            return;
        }

        string? providedPin = ctx.Request.Headers["X-Owl-Pin"].FirstOrDefault() ?? ctx.Request.Query["pin"].FirstOrDefault();
        string encoded = ctx.Request.Headers[LanBroadcastIdentity.PasswordHeader].ToString();
        bool authorized = requestedId is not null
            ? LanBroadcastIdentity.VerifyPassword(_pin, LanBroadcastIdentity.DecodePassword(encoded))
            : PinValidator.VerifyConstantTime(_pin, providedPin);
        if (!authorized)
        {
            ctx.Response.StatusCode = 401;
            return;
        }

        string path = ctx.Request.Path.Value ?? "/";
        if (HttpMethods.IsGet(ctx.Request.Method) &&
            (path.Equals("/frame", StringComparison.OrdinalIgnoreCase) || path.Equals("/stream", StringComparison.OrdinalIgnoreCase)))
        {
            if (!TryTrackViewer(viewerKey, ct))
            {
                ctx.Response.StatusCode = 429;
                return;
            }

            if (path.Equals("/frame", StringComparison.OrdinalIgnoreCase))
                await HandleFrameRequestAsync(ctx, ct).ConfigureAwait(false);
            else
                await HandleMjpegStreamAsync(ctx, viewerKey, ct).ConfigureAwait(false);
        }
        else if (HttpMethods.IsPost(ctx.Request.Method) && path.Equals("/command", StringComparison.OrdinalIgnoreCase))
        {
            await HandleCommandRequestAsync(ctx, viewerKey, ct).ConfigureAwait(false);
        }
        else
        {
            ctx.Response.StatusCode = 404;
        }
    }

    private async Task HandleFrameRequestAsync(HttpContext ctx, CancellationToken ct)
    {
        long.TryParse(ctx.Request.Query["afterSeq"], out long afterSeq);
        bool wait = ctx.Request.Query["wait"] == "1";
        var (frame, seq, flash, mode) = await GetFrameAsync(afterSeq, wait, ct).ConfigureAwait(false);
        if (frame is null || seq == afterSeq)
        {
            ctx.Response.StatusCode = 204;
            return;
        }

        ctx.Response.ContentType = "image/jpeg";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["X-Owl-Seq"] = seq.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ctx.Response.Headers["X-Owl-Flash"] = flash ? "1" : "0";
        ctx.Response.Headers["X-Owl-Mode"] = mode;
        ctx.Response.ContentLength = frame.Length;
        await ctx.Response.Body.WriteAsync(frame, ct).ConfigureAwait(false);
    }

    private async Task HandleMjpegStreamAsync(HttpContext ctx, string viewerKey, CancellationToken ct)
    {
        const string boundary = "owlwatchframe";
        ctx.Response.ContentType = $"multipart/x-mixed-replace; boundary={boundary}";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        long lastSentSeq = 0;
        try
        {
            while (!ct.IsCancellationRequested && TryTrackViewer(viewerKey, ct))
            {
                var (frame, seq, _, _) = await GetFrameAsync(lastSentSeq, wait: true, ct).ConfigureAwait(false);
                if (frame is null || seq == lastSentSeq) continue;

                lastSentSeq = seq;
                byte[] header = Encoding.ASCII.GetBytes(
                    $"--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                await ctx.Response.Body.WriteAsync(header, ct).ConfigureAwait(false);
                await ctx.Response.Body.WriteAsync(frame, ct).ConfigureAwait(false);
                await ctx.Response.Body.WriteAsync(CrlfBytes, ct).ConfigureAwait(false);
                await ctx.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested || ctx.RequestAborted.IsCancellationRequested)
                RemoveViewer(viewerKey);
        }
    }

    private async Task HandleCommandRequestAsync(HttpContext ctx, string viewerKey, CancellationToken ct)
    {
        try
        {
            using JsonDocument doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ct).ConfigureAwait(false);
            string? type = doc.RootElement.ValueKind == JsonValueKind.Object &&
                           doc.RootElement.TryGetProperty("type", out JsonElement typeProp) &&
                           typeProp.ValueKind == JsonValueKind.String
                ? typeProp.GetString()?.Trim().ToLowerInvariant()
                : null;

            if (type == "disconnect")
            {
                RemoveViewer(viewerKey);
                if (_broadcastId is null) CommandReceived?.Invoke(type, doc.RootElement.Clone());
            }
            else if (type is "flash" or "quality")
            {
                if (!TryTrackViewer(viewerKey, ct))
                {
                    ctx.Response.StatusCode = 429;
                    return;
                }
                CommandReceived?.Invoke(type, doc.RootElement.Clone());
            }
            else
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            await ctx.Response.WriteAsJsonAsync(new { ok = true }, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            ctx.Response.StatusCode = 400;
        }
    }

    private async Task<(byte[]? Frame, long Seq, bool Flash, string Mode)> GetFrameAsync(
        long afterSeq, bool wait, CancellationToken ct)
    {
        Task newFrame;
        lock (_frameLock)
        {
            if (!wait || (_latestJpeg is not null && _seq != afterSeq))
                return (_latestJpeg, _seq, _flashOn, _mode);
            newFrame = _nextFrame.Task;
        }

        try { await newFrame.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
        catch (TimeoutException) { }

        lock (_frameLock)
            return (_latestJpeg, _seq, _flashOn, _mode);
    }

    private bool TryTrackViewer(string viewerKey, CancellationToken ct)
    {
        lock (_viewerLock)
        {
            if (ct.IsCancellationRequested) return false;
            int previousCount = _viewers.Count;
            if (!_viewers.ContainsKey(viewerKey) && previousCount == MaxConcurrentViewers) return false;
            _viewers[viewerKey] = Environment.TickCount64;
            if (_viewers.Count != previousCount) NotifyViewersLocked();
            return true;
        }
    }

    private async Task ExpireViewersAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                lock (_viewerLock)
                {
                    if (ct.IsCancellationRequested) break;
                    long cutoff = Environment.TickCount64 - ViewerStaleMs;
                    string[] expired = _viewers.Where(viewer => viewer.Value < cutoff).Select(viewer => viewer.Key).ToArray();
                    foreach (string viewer in expired) _viewers.Remove(viewer);
                    if (expired.Length > 0) NotifyViewersLocked();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void RemoveViewer(string viewerKey)
    {
        lock (_viewerLock)
        {
            if (_viewers.Remove(viewerKey)) NotifyViewersLocked();
        }
    }

    private void NotifyViewersLocked()
    {
        if (_viewers.Count == 0 && _broadcastId is not null)
        {
            lock (_frameLock) _latestJpeg = null;
        }
        ViewersChanged?.Invoke(_viewers.Count, _viewers.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    private static TaskCompletionSource NewFrameSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => Stop();
}
