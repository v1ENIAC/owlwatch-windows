using System.Diagnostics;
using System.Security.Cryptography;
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
    void ShutdownForUpdate();
    void SetBroadcastWakeRequired(bool required);
    string? PickBackgroundImageFile();
    void PostJsonToWeb(string json);
}

public sealed class WebBridgeRouter : IDisposable
{
    public const string AppVersion = "1.7.8";
    public const string AppPublisher = "ProjectTieneDiaga";
    public const string AppLicense = "MIT";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IWindowBridgeHost _host;
    private readonly SettingsService _settingsService;
    private readonly BluetoothInteropService _bluetoothService;
    private readonly BluetoothRfcommTransport _btTransport;
    private readonly LanDiscoveryService _lanDiscoveryService;
    private readonly LanStreamServer _lanStreamServer;
    private readonly LanStreamClient _lanStreamClient;
    private readonly TieneDiagaRelayService _relayService;
    private readonly GitHubOtaService _otaService;
    private readonly SemaphoreSlim _relayPushGate = new(2, 2);
    private readonly object _broadcastLock = new();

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
        GitHubOtaService otaService,
        BluetoothRfcommTransport? btTransport = null)
    {
        _host = host;
        _settingsService = settingsService;
        _bluetoothService = bluetoothService;
        _btTransport = btTransport ?? new BluetoothRfcommTransport();
        _lanDiscoveryService = lanDiscoveryService;
        _lanStreamServer = lanStreamServer;
        _lanStreamClient = lanStreamClient;
        _relayService = relayService;
        _otaService = otaService;

        _lanDiscoveryService.PeerFound += peer => PushEvent("lan.peerFound", peer);
        _lanStreamServer.ViewersChanged += (count, viewers) =>
            PushEvent("broadcast.viewersChanged", new { count, viewers });
        _lanStreamServer.CommandReceived += (cmdType, rawPayload) =>
        {
            PushEvent("broadcast.command", new { type = cmdType, payload = rawPayload });
            if (string.Equals(cmdType, "quality", StringComparison.OrdinalIgnoreCase))
            {
                string preset = ReadFirstString(rawPayload, ["preset", "quality", "mode"], "sd").ToLowerInvariant();
                PushEvent("broadcast.quality", new { preset, quality = preset, payload = rawPayload });
            }
        };
        _lanStreamClient.FrameReceived += frame => PushViewerFrame(frame);
        _lanStreamClient.ErrorOccurred += msg =>
            PushEvent("viewer.error", new { error = msg });

        _btTransport.FrameReceived += frame => PushViewerFrame(frame);
        _btTransport.CommandReceived += (cmdType, rawPayload) =>
        {
            PushEvent("broadcast.command", new { type = cmdType, payload = rawPayload });
            if (string.Equals(cmdType, "quality", StringComparison.OrdinalIgnoreCase))
            {
                string preset = ExtractQualityPresetFromRawJson(rawPayload);
                PushEvent("broadcast.quality", new { preset, quality = preset });
            }
        };
        _btTransport.ViewersChanged += (count, viewers) =>
            PushEvent("broadcast.viewersChanged", new { count, viewers });
        _btTransport.ErrorOccurred += msg =>
            PushEvent("app.toast", new { level = "error", message = msg });
    }

    private static string ExtractQualityPresetFromRawJson(string rawJson)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            string preset = ReadFirstString(doc.RootElement, ["preset", "quality", "mode"], "sd").ToLowerInvariant();
            return preset is "sd" or "hd" or "fhd" ? preset : "sd";
        }
        catch
        {
            return "sd";
        }
    }

    private void PushViewerFrame(ViewerFrameEvent frame)
    {
        PushEvent("viewer.frame", new
        {
            dataUrl = frame.DataUrl,
            jpegBase64 = frame.DataUrl,
            seq = frame.Seq,
            battery = frame.Battery,
            charging = frame.Charging,
            tempC = frame.TempC,
            flashOn = frame.FlashOn,
            mode = frame.Mode,
            fps = frame.Fps
        });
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
                return BuildSettingsResponse(_settingsService.Get());

            case "settings.save":
            {
                AppSettings existing = _settingsService.Get();
                AppSettings incoming = payload.HasValue
                    ? JsonSerializer.Deserialize<AppSettings>(payload.Value.GetRawText(), JsonOptions) ?? new AppSettings()
                    : new AppSettings();
                incoming.LocalBroadcastId = existing.LocalBroadcastId;

                if (!HasProperty(payload, "customBackgroundPath") && !string.IsNullOrWhiteSpace(existing.CustomBackgroundPath))
                {
                    incoming.CustomBackgroundPath = existing.CustomBackgroundPath;
                }

                if (!HasProperty(payload, "connectionHistory"))
                {
                    incoming.ConnectionHistory = existing.ConnectionHistory;
                }

                if (!HasProperty(payload, "fpsLimitUnlocked"))
                {
                    incoming.FpsLimitUnlocked = existing.FpsLimitUnlocked;
                }
                if (!HasProperty(payload, "sdMaxFps"))
                {
                    incoming.SdMaxFps = existing.SdMaxFps;
                }
                if (!HasProperty(payload, "hdMaxFps"))
                {
                    incoming.HdMaxFps = existing.HdMaxFps;
                }
                if (!HasProperty(payload, "fhdMaxFps"))
                {
                    incoming.FhdMaxFps = existing.FhdMaxFps;
                }

                if (!HasProperty(payload, "pinLocalSettings"))
                {
                    incoming.PinLocalSettings = existing.PinLocalSettings;
                }
                if (!HasProperty(payload, "pinnedLocalPin"))
                {
                    incoming.PinnedLocalPin = existing.PinnedLocalPin;
                }
                if (!HasProperty(payload, "pinRemoteSettings"))
                {
                    incoming.PinRemoteSettings = existing.PinRemoteSettings;
                }
                if (!HasProperty(payload, "pinnedRemotePin"))
                {
                    incoming.PinnedRemotePin = existing.PinnedRemotePin;
                }
                if (!HasProperty(payload, "pinnedRemoteEndpoint"))
                {
                    incoming.PinnedRemoteEndpoint = existing.PinnedRemoteEndpoint;
                }

                if (!HasProperty(payload, "imageEnhancementEnabled"))
                {
                    incoming.ImageEnhancementEnabled = existing.ImageEnhancementEnabled;
                }
                if (!HasProperty(payload, "imageEnhancementPreset"))
                {
                    incoming.ImageEnhancementPreset = existing.ImageEnhancementPreset;
                }
                if (!HasProperty(payload, "imageEnhancementSharpness"))
                {
                    incoming.ImageEnhancementSharpness = existing.ImageEnhancementSharpness;
                }
                if (!HasProperty(payload, "imageEnhancementDenoise"))
                {
                    incoming.ImageEnhancementDenoise = existing.ImageEnhancementDenoise;
                }
                if (!HasProperty(payload, "imageEnhancementLowLight"))
                {
                    incoming.ImageEnhancementLowLight = existing.ImageEnhancementLowLight;
                }
                if (!HasProperty(payload, "imageEnhancementAllQualities"))
                {
                    incoming.ImageEnhancementAllQualities = existing.ImageEnhancementAllQualities;
                }

                if (!HasProperty(payload, "deviceRole") && HasProperty(payload, "defaultRole"))
                {
                    incoming.DeviceRole = incoming.DefaultRole;
                }

                AppSettings saved = _settingsService.Save(incoming);
                return BuildSettingsResponse(saved);
            }

            case "settings.pickBackground":
            {
                string? savedPath = _host.PickBackgroundImageFile();
                if (string.IsNullOrWhiteSpace(savedPath))
                {
                    return new { cancelled = true };
                }

                string dataUrl = _settingsService.SetCustomBackgroundPath(savedPath);
                return new
                {
                    cancelled = false,
                    path = savedPath,
                    customBackgroundDataUrl = dataUrl
                };
            }

            case "settings.resetBackground":
            {
                _settingsService.ResetCustomBackground();
                return new
                {
                    reset = true,
                    customBackgroundDataUrl = ""
                };
            }

            case "settings.verifyMasterPassword":
            {
                string password = ReadString(payload, "password");
                if (MasterPasswordValidator.Verify(password))
                {
                    _settingsService.SetTieneDiagaUnlocked(true);
                    return new { unlocked = true, valid = true, matched = true, ok = true };
                }

                return new { unlocked = false, valid = false, matched = false, ok = false, error = "Hatalı master şifre." };
            }

            case "history.list":
            {
                string mode = ReadString(payload, "mode");
                List<ConnectionHistoryEntry> items = _settingsService.ListHistory(mode);
                return new { items };
            }

            case "history.save":
            {
                var entry = new ConnectionHistoryEntry
                {
                    Id = ReadString(payload, "id"),
                    Mode = ReadString(payload, "mode", "lan"),
                    Label = ReadString(payload, "label"),
                    Endpoint = ReadFirstString(payload, ["endpoint", "ipPort", "host"]),
                    Pin = ReadString(payload, "pin"),
                    BtAddress = ReadFirstString(payload, ["btAddress", "bluetoothAddress", "address"]),
                    BtName = ReadFirstString(payload, ["btName", "bluetoothName", "name"]),
                    LastUsedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                List<ConnectionHistoryEntry> items = _settingsService.UpsertHistory(entry);
                return new { saved = true, items };
            }

            case "history.remove":
            {
                string id = ReadString(payload, "id");
                List<ConnectionHistoryEntry> items = _settingsService.RemoveHistory(id);
                return new { removed = true, items };
            }

            case "history.clear":
            {
                string mode = ReadString(payload, "mode");
                List<ConnectionHistoryEntry> items = _settingsService.ClearHistory(mode);
                return new { cleared = true, items };
            }

            case "bt.listPaired":
                return await Task.Run(() => _bluetoothService.ListPairedDevices()).ConfigureAwait(false);

            case "bt.scanNearby":
                return await _bluetoothService.ScanNearbyDevicesAsync().ConfigureAwait(false);

            case "bt.pairDevice":
            {
                string address = ReadFirstString(payload, ["address", "btAddress", "macAddress"]);
                BluetoothPairResult res = await _bluetoothService.PairDeviceAsync(address).ConfigureAwait(false);
                return new { initiated = res.Initiated, openedSettings = res.OpenedSettings, message = res.Message };
            }

            case "bt.openPairingSettings":
            {
                Process.Start(new ProcessStartInfo("ms-settings:bluetooth")
                {
                    UseShellExecute = true
                });
                return new { opened = true };
            }

            case "lan.discoverStart":
                _lanDiscoveryService.StartListening(_settingsService.Get().LanPort);
                return new { listening = true };

            case "lan.discoverStop":
                _lanDiscoveryService.StopListening();
                return new { listening = false };

            case "lan.getLocalIp":
            {
                string broadcastId = GetLocalBroadcastId(renew: false);
                AppSettings s = _settingsService.Get();
                string ip = LanDiscoveryService.GetPrimaryLocalIpv4();
                return new { ip, port = s.LanPort, endpoint = $"{ip}:{s.LanPort}", broadcastId };
            }

            case "lan.renewBroadcastId":
                return new { broadcastId = GetLocalBroadcastId(renew: true) };

            case "lan.refreshRemoteEndpoint":
            {
                string ip = LanDiscoveryService.GetPrimaryLocalIpv4();
                int currentPort = ReadInt(payload, "currentPort", 0);
                int port = RandomNumberGenerator.GetInt32(41900, 59900);
                for (int attempt = 0; attempt < 8 && port == currentPort; attempt++)
                {
                    port = RandomNumberGenerator.GetInt32(41900, 59900);
                }

                return new { ip, port, endpoint = $"{ip}:{port}" };
            }

            case "broadcast.start":
                lock (_broadcastLock) return HandleBroadcastStart(payload);

            case "broadcast.stop":
                StopBroadcastInternal();
                return new { broadcasting = false };

            case "broadcast.frame":
                return await HandleBroadcastFrameAsync(payload).ConfigureAwait(false);

            case "viewer.connect":
                return HandleViewerConnect(payload);

            case "viewer.disconnect":
                _lanStreamClient.Disconnect();
                _btTransport.DisconnectViewer();
                return new { connected = false };

            case "viewer.command":
                return await HandleViewerCommandAsync(payload).ConfigureAwait(false);

            case "tienediaga.pairClaim":
            {
                string code = ReadFirstString(payload, ["code", "pairCode"]);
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
                string assetName = ReadString(payload, "assetName");
                bool launch = ReadBool(payload, "launch", true);
                string savedPath = await _otaService.DownloadAndVerifyAsync(downloadUrl, sha256, assetName).ConfigureAwait(false);
                if (launch)
                {
                    var installer = new ProcessStartInfo
                    {
                        FileName = savedPath,
                        UseShellExecute = true
                    };
                    if (GitHubOtaService.ResolveSafeUpdateFileName(assetName, downloadUrl)
                        .Equals(GitHubOtaService.PreferredInstallerAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        installer.ArgumentList.Add($"/OWLUPDATEPID={Environment.ProcessId}");
                    }
                    using Process process = Process.Start(installer)
                        ?? throw new InvalidOperationException("Güncelleme kurucusu başlatılamadı.");
                    _host.ShutdownForUpdate();
                }
                return new
                {
                    verified = true,
                    launched = launch,
                    path = savedPath,
                    message = launch
                        ? "Güncelleme doğrulandı, kurulum başlatılıyor ve uygulama kapatılıyor."
                        : "Güncelleme indirildi ve SHA-256 doğrulamasından geçti."
                };
            }

            default:
                throw new NotSupportedException($"Desteklenmeyen köprü komutu: {type}");
        }
    }

    private static object BuildSettingsResponse(AppSettings s)
    {
        return new
        {
            deviceRole = s.DeviceRole,
            defaultRole = s.DefaultRole,
            defaultQuality = s.DefaultQuality,
            defaultCameraId = s.DefaultCameraId,
            customBackgroundPath = s.CustomBackgroundPath,
            customBackgroundDataUrl = SettingsService.ReadCustomBackgroundDataUrl(s.CustomBackgroundPath),
            tieneDiagaUnlocked = s.TieneDiagaUnlocked,
            fpsLimitUnlocked = s.FpsLimitUnlocked,
            sdMaxFps = s.SdMaxFps,
            hdMaxFps = s.HdMaxFps,
            fhdMaxFps = s.FhdMaxFps,
            launchAtStartup = s.LaunchAtStartup,
            minimizeToTray = s.MinimizeToTray,
            hardwareAcceleration = s.HardwareAcceleration,
            autoCheckUpdates = s.AutoCheckUpdates,
            lanPort = s.LanPort,
            tieneDiagaOrigin = s.TieneDiagaOrigin,
            pinLocalSettings = s.PinLocalSettings,
            pinnedLocalPin = s.PinnedLocalPin,
            pinRemoteSettings = s.PinRemoteSettings,
            pinnedRemotePin = s.PinnedRemotePin,
            pinnedRemoteEndpoint = s.PinnedRemoteEndpoint,
            imageEnhancementEnabled = s.ImageEnhancementEnabled,
            imageEnhancementPreset = s.ImageEnhancementPreset,
            imageEnhancementSharpness = s.ImageEnhancementSharpness,
            imageEnhancementDenoise = s.ImageEnhancementDenoise,
            imageEnhancementLowLight = s.ImageEnhancementLowLight,
            imageEnhancementAllQualities = s.ImageEnhancementAllQualities,
            connectionHistory = s.ConnectionHistory,
            appVersion = AppVersion,
            publisher = AppPublisher,
            license = AppLicense
        };
    }

    private object HandleBroadcastStart(JsonElement? payload)
    {
        string mode = ReadString(payload, "mode", "local").ToLowerInvariant();
        string pin = ReadString(payload, "pin");
        AppSettings settings = _settingsService.Get();
        int requestedPort = ResolveRequestedPort(payload, settings.LanPort);

        StopBroadcastInternal();
        _activeBroadcastMode = mode;

        if (mode == "bluetooth")
        {
            _btTransport.StartServer();
            _isBroadcasting = true;
            _host.SetBroadcastWakeRequired(true);
            return new
            {
                broadcasting = true,
                mode = "bluetooth",
                endpoint = "Bluetooth RFCOMM"
            };
        }

        string? broadcastId = null;
        if (mode is "local" or "lan")
        {
            broadcastId = GetLocalBroadcastId(renew: false);
            _lanStreamServer.Start(requestedPort, pin, broadcastId);
            AdvertiseLocalBroadcast(broadcastId, requestedPort, settings.LanPort);
        }
        else if (mode == "remote")
        {
            if (PinValidator.IsValidFormat(pin))
            {
                _lanStreamServer.Start(requestedPort, pin);
            }
        }

        _isBroadcasting = true;
        _host.SetBroadcastWakeRequired(true);
        string localIp = LanDiscoveryService.GetPrimaryLocalIpv4();
        return new
        {
            broadcasting = true,
            mode,
            port = requestedPort,
            broadcastId,
            endpoint = $"{localIp}:{requestedPort}"
        };
    }

    private string GetLocalBroadcastId(bool renew)
    {
        lock (_broadcastLock)
        {
            AppSettings settings = _settingsService.Get();
            if (!renew && LanBroadcastIdentity.IsValidId(settings.LocalBroadcastId))
                return settings.LocalBroadcastId;

            string id = LanBroadcastIdentity.NewId(settings.LocalBroadcastId);
            settings.LocalBroadcastId = id;
            _settingsService.Save(settings);
            if (renew && _isBroadcasting && _activeBroadcastMode is ("local" or "lan"))
            {
                _lanStreamServer.SetBroadcastId(id);
                AdvertiseLocalBroadcast(id, _lanStreamServer.ListeningPort, settings.LanPort);
            }
            return id;
        }
    }

    private void AdvertiseLocalBroadcast(string id, int port, int discoveryPort)
    {
        _lanDiscoveryService.StartAdvertising(
            LanBroadcastIdentity.ServiceName(id), $"Owlwatch Desktop ({Environment.MachineName})", port, discoveryPort);
    }

    private static int ResolveRequestedPort(JsonElement? payload, int fallbackPort)
    {
        int explicitPort = ReadInt(payload, "port", 0);
        if (explicitPort is >= 1024 and <= 65535)
        {
            return explicitPort;
        }

        string endpoint = ReadFirstString(payload, ["endpoint", "ipPort"]);
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            int colon = endpoint.LastIndexOf(':');
            if (colon >= 0 && colon + 1 < endpoint.Length &&
                int.TryParse(endpoint[(colon + 1)..].Trim(), out int parsedPort) &&
                parsedPort is >= 1024 and <= 65535)
            {
                return parsedPort;
            }
        }

        return fallbackPort is >= 1024 and <= 65535 ? fallbackPort : LanDiscoveryService.DefaultStreamPort;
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
        string quality = ReadString(payload, "mode", "sd");

        if (_activeBroadcastMode == "bluetooth")
        {
            _btTransport.PublishFrame(jpegBytes, battery: 100, charging: true, tempC: null, flashOn: flashOn, mode: quality);
            return new { accepted = true };
        }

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
        if (mode == "bluetooth")
        {
            string btAddress = ReadFirstString(payload, ["btAddress", "bluetoothAddress", "address"]).Trim();
            string btName = ReadFirstString(payload, ["btName", "bluetoothName", "name"]).Trim();

            if (payload.HasValue &&
                payload.Value.ValueKind == JsonValueKind.Object &&
                payload.Value.TryGetProperty("bluetoothDevice", out JsonElement btDev) &&
                btDev.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(btAddress))
                {
                    btAddress = ReadFirstString(btDev, ["address", "btAddress", "id"]).Trim();
                }
                if (string.IsNullOrWhiteSpace(btName))
                {
                    btName = ReadFirstString(btDev, ["name", "btName"]).Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(btAddress) && string.IsNullOrWhiteSpace(btName))
            {
                throw new ArgumentException("Bluetooth bağlantısı için bir cihaz seçmelisiniz.");
            }

            _lanStreamClient.Disconnect();
            if (!string.IsNullOrWhiteSpace(btAddress))
            {
                _btTransport.Connect(btAddress);
            }

            return new
            {
                connected = true,
                mode = "bluetooth",
                btName = string.IsNullOrWhiteSpace(btName) ? btAddress : btName,
                btAddress
            };
        }

        _btTransport.DisconnectViewer();
        string endpoint = ReadFirstString(payload, ["endpoint", "ipPort", "host"]);
        string pin = ReadString(payload, "pin");
        string broadcastId = ReadString(payload, "broadcastId");
        int defaultPort = _settingsService.Get().LanPort;

        if (mode is ("local" or "lan") && !string.IsNullOrEmpty(broadcastId))
        {
            _lanDiscoveryService.StartListening(defaultPort);
            _lanStreamClient.ConnectById(broadcastId, pin, () => _lanDiscoveryService.FindEndpoint(broadcastId));
        }
        else
        {
            _lanStreamClient.Connect(endpoint, defaultPort, pin);
        }
        return new { connected = true, mode, endpoint, broadcastId };
    }

    private async Task<object> HandleViewerCommandAsync(JsonElement? payload)
    {
        string cmdType = ReadFirstString(payload, ["type", "cmd"]).ToLowerInvariant();
        if (cmdType == "audio")
        {
            return new { sent = true, ignored = false };
        }
        if (cmdType is not ("flash" or "disconnect" or "quality"))
        {
            throw new ArgumentException($"Geçersiz izleyici komutu: {cmdType}");
        }

        string qualityPreset = ReadFirstString(payload, ["preset", "quality", "mode"], "sd").ToLowerInvariant();
        object cmdObj = cmdType switch
        {
            "flash" => new { type = "flash", enabled = ReadBool(payload, "enabled", false) },
            "quality" => new { type = "quality", preset = qualityPreset },
            _ => new { type = "disconnect" }
        };

        if (_btTransport.IsViewerConnected)
        {
            await _btTransport.SendCommandAsync(cmdObj).ConfigureAwait(false);
        }
        else
        {
            await _lanStreamClient.SendCommandAsync(cmdObj).ConfigureAwait(false);
        }

        return new { sent = true };
    }

    private void StopBroadcastInternal()
    {
        lock (_broadcastLock)
        {
            _isBroadcasting = false;
            _activeBroadcastMode = "";
            _host.SetBroadcastWakeRequired(false);
            _lanDiscoveryService.StopAdvertising();
            _lanStreamServer.Stop();
            _btTransport.StopServer();
        }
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

    private static bool HasProperty(JsonElement? payload, string key)
    {
        return payload.HasValue &&
               payload.Value.ValueKind == JsonValueKind.Object &&
               payload.Value.TryGetProperty(key, out _);
    }

    private static string ReadFirstString(JsonElement? payload, string[] keys, string fallback = "")
    {
        foreach (string key in keys)
        {
            string val = ReadString(payload, key);
            if (!string.IsNullOrWhiteSpace(val))
            {
                return val;
            }
        }
        return fallback;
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

    private static int ReadInt(JsonElement? payload, string key, int fallback = 0)
    {
        if (payload.HasValue &&
            payload.Value.ValueKind == JsonValueKind.Object &&
            payload.Value.TryGetProperty(key, out JsonElement el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num))
            {
                return num;
            }
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int parsed))
            {
                return parsed;
            }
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
        _btTransport.Dispose();
        _relayService.Dispose();
        _otaService.Dispose();
        _relayPushGate.Dispose();
    }
}
