using System.Diagnostics;
using System.Text.Json;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;
using Owlwatch.Desktop.Services;

namespace Owlwatch.Desktop.Bridge;

public interface IWindowBridgeHost
{
    void DragMoveWindow();
    void MinimizeWindow();
    void ToggleMaximizeWindow();
    void CloseOrHideWindow();
    void PostJsonToWeb(string json);
}

public sealed class WebBridgeRouter : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IWindowBridgeHost _host;
    private readonly SettingsService _settingsService;
    private readonly BluetoothInteropService _bluetoothService;
    private readonly LanDiscoveryService _lanDiscoveryService;
    private readonly LanStreamServer _lanStreamServer;
    private readonly LanStreamClient _lanStreamClient;
    private readonly TieneDiagaRelayService _relayService;
    private readonly GitHubOtaService _otaService;
    private readonly SemaphoreSlim _relayPushGate = new(2, 2);

    private volatile string _activeBroadcastMode = "";
    private volatile bool _isBroadcasting;

    public WebBridgeRouter(
        IWindowBridgeHost host,
        SettingsService settingsService,
        BluetoothInteropService bluetoothService,
        LanDiscoveryService lanDiscoveryService,
        LanStreamServer lanStreamServer,
        LanStreamClient lanStreamClient,
        TieneDiagaRelayService relayService,
        GitHubOtaService otaService)
    {
        _host = host;
        _settingsService = settingsService;
        _bluetoothService = bluetoothService;
        _lanDiscoveryService = lanDiscoveryService;
        _lanStreamServer = lanStreamServer;
        _lanStreamClient = lanStreamClient;
        _relayService = relayService;
        _otaService = otaService;

        _lanDiscoveryService.PeerFound += peer => PushEvent("lan.peerFound", peer);
        _lanStreamServer.ViewersChanged += (count, viewers) =>
            PushEvent("broadcast.viewersChanged", new { count, viewers });
        _lanStreamServer.CommandReceived += (cmdType, rawPayload) =>
            PushEvent("broadcast.command", new { type = cmdType, payload = rawPayload });
        _lanStreamClient.FrameReceived += frame =>
            PushEvent("viewer.frame", new
            {
                dataUrl = frame.DataUrl,
                seq = frame.Seq,
                battery = frame.Battery,
                charging = frame.Charging,
                tempC = frame.TempC,
                flashOn = frame.FlashOn,
                mode = frame.Mode,
                fps = frame.Fps
            });
        _lanStreamClient.ErrorOccurred += msg =>
            PushEvent("app.toast", new { level = "error", message = msg });
    }

    public void StopActiveBroadcastFromTray()
    {
        StopBroadcastInternal();
        PushEvent("broadcast.command", new { type = "disconnect" });
        PushEvent("app.toast", new { level = "info", message = "Yayın sistem tepsisinden durduruldu." });
    }

    public void NotifyWindowStateChanged(string state)
    {
        PushEvent("window.stateChanged", new { state });
    }

    public async Task HandleWebMessageAsync(string rawJson)
    {
        BridgeRequest? req;
        try
        {
            req = JsonSerializer.Deserialize<BridgeRequest>(rawJson, JsonOptions);
        }
        catch
        {
            return;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Type))
        {
            return;
        }

        try
        {
            object? data = await DispatchAsync(req.Type.Trim(), req.Payload).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(req.RequestId))
            {
                SendResponse(req.RequestId, ok: true, data: data, error: null);
            }
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrEmpty(req.RequestId))
            {
                SendResponse(req.RequestId, ok: false, data: null, error: ex.Message);
            }
        }
    }

    private async Task<object?> DispatchAsync(string type, JsonElement? payload)
    {
        switch (type)
        {
            case "window.drag":
                _host.DragMoveWindow();
                return new { ok = true };

            case "window.minimize":
                _host.MinimizeWindow();
                return new { ok = true };

            case "window.toggleMaximize":
                _host.ToggleMaximizeWindow();
                return new { ok = true };

            case "window.close":
                _host.CloseOrHideWindow();
                return new { ok = true };

            case "settings.get":
                return _settingsService.Get();

            case "settings.save":
            {
                AppSettings incoming = payload.HasValue
                    ? JsonSerializer.Deserialize<AppSettings>(payload.Value.GetRawText(), JsonOptions) ?? new AppSettings()
                    : new AppSettings();
                return _settingsService.Save(incoming);
            }

            case "bt.listPaired":
                return await Task.Run(() => _bluetoothService.ListPairedDevices()).ConfigureAwait(false);

            case "lan.discoverStart":
                _lanDiscoveryService.StartListening(_settingsService.Get().LanPort);
                return new { listening = true };

            case "lan.discoverStop":
                _lanDiscoveryService.StopListening();
                return new { listening = false };

            case "lan.getLocalIp":
            {
                AppSettings s = _settingsService.Get();
                string ip = LanDiscoveryService.GetPrimaryLocalIpv4();
                return new { ip, port = s.LanPort, endpoint = $"{ip}:{s.LanPort}" };
            }

            case "broadcast.start":
                return HandleBroadcastStart(payload);

            case "broadcast.stop":
                StopBroadcastInternal();
                return new { broadcasting = false };

            case "broadcast.frame":
                return await HandleBroadcastFrameAsync(payload).ConfigureAwait(false);

            case "viewer.connect":
                return HandleViewerConnect(payload);

            case "viewer.disconnect":
                _lanStreamClient.Disconnect();
                return new { connected = false };

            case "viewer.command":
                return await HandleViewerCommandAsync(payload).ConfigureAwait(false);

            case "tienediaga.pairClaim":
            {
                string code = ReadString(payload, "code");
                string deviceName = ReadString(payload, "deviceName", Environment.MachineName);
                string origin = _settingsService.Get().TieneDiagaOrigin;
                return await _relayService.ClaimPairCodeAsync(origin, code, deviceName).ConfigureAwait(false);
            }

            case "tienediaga.status":
                return _relayService.GetSafePairingStatus();

            case "tienediaga.unpair":
                _relayService.Unpair();
                return new { paired = false };

            case "ota.check":
                return await _otaService.CheckForUpdateAsync().ConfigureAwait(false);

            case "ota.downloadAndVerify":
            {
                string downloadUrl = ReadString(payload, "downloadUrl");
                string sha256 = ReadString(payload, "sha256");
                bool launch = ReadBool(payload, "launch", false);
                string savedPath = await _otaService.DownloadAndVerifyAsync(downloadUrl, sha256).ConfigureAwait(false);
                if (launch)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = savedPath,
                        UseShellExecute = true
                    });
                }
                return new { verified = true, path = savedPath };
            }

            default:
                throw new NotSupportedException($"Desteklenmeyen köprü komutu: {type}");
        }
    }

    private object HandleBroadcastStart(JsonElement? payload)
    {
        string mode = ReadString(payload, "mode", "local").ToLowerInvariant();
        string pin = ReadString(payload, "pin");
        AppSettings settings = _settingsService.Get();

        StopBroadcastInternal();
        _activeBroadcastMode = mode;

        if (mode is "local" or "lan")
        {
            string validPin = PinValidator.RequireValidPin(pin);
            _lanStreamServer.Start(settings.LanPort, validPin);
            _lanDiscoveryService.StartAdvertising(
                Environment.MachineName,
                $"Owlwatch Desktop ({Environment.MachineName})",
                settings.LanPort,
                settings.LanPort);
        }
        else if (mode == "remote")
        {
            // Verify device is paired for TieneDiaga cloud relay (or allow LAN fallback if PIN provided).
            if (PinValidator.IsValidFormat(pin))
            {
                _lanStreamServer.Start(settings.LanPort, pin);
            }
        }

        _isBroadcasting = true;
        string localIp = LanDiscoveryService.GetPrimaryLocalIpv4();
        return new
        {
            broadcasting = true,
            mode,
            endpoint = $"{localIp}:{settings.LanPort}"
        };
    }

    private async Task<object> HandleBroadcastFrameAsync(JsonElement? payload)
    {
        if (!_isBroadcasting)
        {
            return new { accepted = false };
        }

        string base64 = ReadString(payload, "jpegBase64");
        if (string.IsNullOrWhiteSpace(base64))
        {
            return new { accepted = false };
        }

        int comma = base64.IndexOf(',');
        if (comma >= 0)
        {
            base64 = base64[(comma + 1)..];
        }

        byte[] jpegBytes = Convert.FromBase64String(base64);
        bool flashOn = ReadBool(payload, "flashOn", false);
        string quality = ReadString(payload, "mode", "hd");

        if (_lanStreamServer.IsRunning)
        {
            _lanStreamServer.PublishFrame(jpegBytes, flashOn, quality);
        }

        if (_activeBroadcastMode == "remote")
        {
            if (!_relayPushGate.Wait(0))
            {
                return new { accepted = true, dropped = true };
            }

            try
            {
                string origin = _settingsService.Get().TieneDiagaOrigin;
                RelayFramePushResult result = await _relayService.PushFrameAsync(
                    origin: origin,
                    jpegBytes: jpegBytes,
                    battery: 100,
                    charging: true,
                    tempC: null,
                    flashOn: flashOn,
                    mode: quality).ConfigureAwait(false);

                foreach (RelayCommandDto cmd in result.Commands)
                {
                    PushEvent("broadcast.command", cmd);
                }

                return new { accepted = true, seq = result.Seq, rttMs = result.RttMs };
            }
            finally
            {
                _relayPushGate.Release();
            }
        }

        return new { accepted = true };
    }

    private object HandleViewerConnect(JsonElement? payload)
    {
        string mode = ReadString(payload, "mode", "local").ToLowerInvariant();
        string endpoint = ReadString(payload, "endpoint");
        string pin = ReadString(payload, "pin");
        int defaultPort = _settingsService.Get().LanPort;

        _lanStreamClient.Connect(endpoint, defaultPort, pin);
        return new { connected = true, mode, endpoint };
    }

    private async Task<object> HandleViewerCommandAsync(JsonElement? payload)
    {
        string cmdType = ReadString(payload, "type").ToLowerInvariant();
        if (cmdType is not ("flash" or "disconnect" or "quality"))
        {
            throw new ArgumentException($"Geçersiz izleyici komutu: {cmdType}");
        }

        object cmdObj = cmdType switch
        {
            "flash" => new { type = "flash", enabled = ReadBool(payload, "enabled", false) },
            "quality" => new { type = "quality", preset = ReadString(payload, "preset", "hd").ToLowerInvariant() },
            _ => new { type = "disconnect" }
        };

        await _lanStreamClient.SendCommandAsync(cmdObj).ConfigureAwait(false);
        return new { sent = true };
    }

    private void StopBroadcastInternal()
    {
        _isBroadcasting = false;
        _activeBroadcastMode = "";
        _lanDiscoveryService.StopAdvertising();
        _lanStreamServer.Stop();
    }

    private void SendResponse(string requestId, bool ok, object? data, string? error)
    {
        var resp = new BridgeResponse
        {
            Type = "response",
            RequestId = requestId,
            Ok = ok,
            Data = data,
            Error = error
        };
        _host.PostJsonToWeb(JsonSerializer.Serialize(resp));
    }

    private void PushEvent(string eventType, object? payload)
    {
        var ev = new BridgePushEvent
        {
            Type = eventType,
            Payload = payload
        };
        _host.PostJsonToWeb(JsonSerializer.Serialize(ev));
    }

    private static string ReadString(JsonElement? payload, string key, string fallback = "")
    {
        if (payload.HasValue &&
            payload.Value.ValueKind == JsonValueKind.Object &&
            payload.Value.TryGetProperty(key, out JsonElement el) &&
            el.ValueKind == JsonValueKind.String)
        {
            return el.GetString() ?? fallback;
        }
        return fallback;
    }

    private static bool ReadBool(JsonElement? payload, string key, bool fallback = false)
    {
        if (payload.HasValue &&
            payload.Value.ValueKind == JsonValueKind.Object &&
            payload.Value.TryGetProperty(key, out JsonElement el) &&
            el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return el.GetBoolean();
        }
        return fallback;
    }

    public void Dispose()
    {
        StopBroadcastInternal();
        _lanStreamClient.Dispose();
        _lanStreamServer.Dispose();
        _lanDiscoveryService.Dispose();
        _relayService.Dispose();
        _otaService.Dispose();
        _relayPushGate.Dispose();
    }
}
