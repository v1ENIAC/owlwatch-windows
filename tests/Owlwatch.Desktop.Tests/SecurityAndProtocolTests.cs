using System.IO;
using System.Security.Cryptography;
using System.Text;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;
using Owlwatch.Desktop.Services;
using Xunit;

namespace Owlwatch.Desktop.Tests;

public sealed class SecurityAndProtocolTests
{
    [Theory]
    [InlineData("https://projecttienediagadv.net.tr/api/owlwatch/stream/frame")]
    [InlineData("https://api.github.com/repos/v1ENIAC/owlwatch-windows/releases/latest")]
    [InlineData("https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.7.0/Owlwatch-Setup-x64.exe")]
    [InlineData("https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.7.0/Owlwatch-Windows-x64.exe")]
    [InlineData("https://objects.githubusercontent.com/owlwatch/asset.exe")]
    [InlineData("https://release-assets.githubusercontent.com/owlwatch/asset.exe")]
    [InlineData("https://github-releases.githubusercontent.com/owlwatch/asset.exe")]
    public void HostAllowlistValidator_Accepts_AllowedHttpsUrls(string url)
    {
        Uri uri = HostAllowlistValidator.RequireAllowedHttpsUri(url);
        Assert.Equal("https", uri.Scheme);
    }

    [Theory]
    [InlineData("http://projecttienediagadv.net.tr/api/owlwatch/stream/frame")]
    [InlineData("https://evil.example.com/payload.exe")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("")]
    public void HostAllowlistValidator_Rejects_DisallowedOrInsecureUrls(string url)
    {
        Assert.False(HostAllowlistValidator.IsAllowedHttpsUrl(url));
    }

    [Fact]
    public void LanStreamClient_NormalizeEndpoint_StripsPrefixesAndSlashes()
    {
        Assert.Equal("192.168.1.107:41890", LanStreamClient.NormalizeEndpoint("http://192.168.1.107:41890/", 41890));
        Assert.Equal("192.168.1.107:41890", LanStreamClient.NormalizeEndpoint("HTTPS://192.168.1.107:41890/frame", 41890));
        Assert.Equal("192.168.1.107:41890", LanStreamClient.NormalizeEndpoint("Owlwatch: 192.168.1.107:41890", 41890));
        Assert.Equal("192.168.1.107:41890", LanStreamClient.NormalizeEndpoint("Owlwatch: 192.168.1.107:41890 (PIN: 1234)", 41890));
        Assert.Equal("192.168.1.107:41890", LanStreamClient.NormalizeEndpoint("192.168.1.107", 41890));
    }

    [Fact]
    public void LanStreamServer_Enforces_MaxFiveConcurrentViewers()
    {
        Assert.Equal(5, LanStreamServer.MaxConcurrentViewers);
    }

    [Fact]
    public void PinValidator_Enforces_FourToSixDigits_And_ConstantTimeMatch()
    {
        Assert.True(PinValidator.IsValidFormat("1234"));
        Assert.True(PinValidator.IsValidFormat("482910"));
        Assert.False(PinValidator.IsValidFormat("123"));
        Assert.False(PinValidator.IsValidFormat("1234567"));
        Assert.False(PinValidator.IsValidFormat("12ab"));

        Assert.True(PinValidator.VerifyConstantTime("482910", "482910"));
        Assert.False(PinValidator.VerifyConstantTime("482910", "482911"));
        Assert.False(PinValidator.VerifyConstantTime("4829", "482910"));
    }

    [Fact]
    public void MasterPasswordValidator_Verifies_ConstantTimeSha256_And_Rejects_Invalid()
    {
        Assert.Equal(64, MasterPasswordValidator.TargetSha256Hex.Length);
        Assert.False(MasterPasswordValidator.Verify(null));
        Assert.False(MasterPasswordValidator.Verify(""));
        Assert.False(MasterPasswordValidator.Verify("   "));
        Assert.False(MasterPasswordValidator.Verify("wrong-password-123"));

        string knownHash = MasterPasswordValidator.ComputeSha256Hex("OwlwatchTestPass!2026");
        Assert.True(MasterPasswordValidator.VerifyAgainstHash("OwlwatchTestPass!2026", knownHash));
        Assert.True(MasterPasswordValidator.VerifyAgainstHash("  OwlwatchTestPass!2026  ", knownHash));
        Assert.False(MasterPasswordValidator.VerifyAgainstHash("owlwatchtestpass!2026", knownHash));
        Assert.False(MasterPasswordValidator.VerifyAgainstHash("wrong", knownHash));
    }

    [Fact]
    public void AppSettings_ImageEnhancement_Defaults_And_SanitizeClamping()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.ImageEnhancementEnabled);
        Assert.True(defaults.ImageEnhancementAllQualities);
        Assert.Equal("balanced", defaults.ImageEnhancementPreset);
        Assert.Equal(60, defaults.ImageEnhancementSharpness);
        Assert.Equal(40, defaults.ImageEnhancementDenoise);
        Assert.Equal(35, defaults.ImageEnhancementLowLight);

        var dirty = new AppSettings
        {
            ImageEnhancementEnabled = false,
            ImageEnhancementAllQualities = false,
            ImageEnhancementPreset = "turbo",
            ImageEnhancementSharpness = -10,
            ImageEnhancementDenoise = 250,
            ImageEnhancementLowLight = 999
        };

        AppSettings clean = dirty.Sanitize();
        Assert.False(clean.ImageEnhancementEnabled);
        Assert.False(clean.ImageEnhancementAllQualities);
        Assert.Equal("balanced", clean.ImageEnhancementPreset);
        Assert.Equal(0, clean.ImageEnhancementSharpness);
        Assert.Equal(100, clean.ImageEnhancementDenoise);
        Assert.Equal(100, clean.ImageEnhancementLowLight);

        var validCustom = new AppSettings { ImageEnhancementPreset = "  LOWLIGHT  " }.Sanitize();
        Assert.Equal("lowlight", validCustom.ImageEnhancementPreset);
    }

    [Fact]
    public void AppSettings_QualityAndFpsLimits_Defaults_And_SanitizeClamping()
    {
        var defaults = new AppSettings();
        Assert.Equal("sd", defaults.DefaultQuality);
        Assert.False(defaults.FpsLimitUnlocked);
        Assert.Equal(15, defaults.SdMaxFps);
        Assert.Equal(20, defaults.HdMaxFps);
        Assert.Equal(20, defaults.FhdMaxFps);

        var dirty = new AppSettings
        {
            DefaultQuality = "4k",
            FpsLimitUnlocked = true,
            SdMaxFps = 0,
            HdMaxFps = 60,
            FhdMaxFps = -5
        }.Sanitize();

        Assert.Equal("sd", dirty.DefaultQuality);
        Assert.True(dirty.FpsLimitUnlocked);
        Assert.Equal(1, dirty.SdMaxFps);
        Assert.Equal(30, dirty.HdMaxFps);
        Assert.Equal(1, dirty.FhdMaxFps);
    }

    [Fact]
    public void BluetoothMacAddress_Parses_And_Formats_RoundTrip()
    {
        Assert.True(BluetoothInteropService.ParseBluetoothAddress("C4:EF:3D:3E:66:C8", out ulong parsed));
        Assert.Equal(0x0000C4EF3D3E66C8UL, parsed);
        Assert.Equal("C4:EF:3D:3E:66:C8", BluetoothInteropService.FormatBluetoothAddress(parsed));

        Assert.True(BluetoothInteropService.ParseBluetoothAddress("c4-ef-3d-3e-66-c8", out ulong dashParsed));
        Assert.Equal(parsed, dashParsed);

        Assert.False(BluetoothInteropService.ParseBluetoothAddress("", out _));
        Assert.False(BluetoothInteropService.ParseBluetoothAddress("ZZ:EF:3D:3E:66:C8", out _));
        Assert.False(BluetoothInteropService.ParseBluetoothAddress("C4:EF:3D", out _));
    }

    [Fact]
    public async Task BluetoothRfcommTransport_Encodes_And_Decodes_OwbtBinaryFrames()
    {
        Assert.Equal(30, BluetoothRfcommTransport.GetSockAddrBthSize());

        byte[] jpegPayload = [0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x22, 0x33, 0xFF, 0xD9];
        byte[] telPayload = Encoding.UTF8.GetBytes("{\"battery\":87,\"charging\":true,\"mode\":\"sd\"}");
        byte[] cmdPayload = Encoding.UTF8.GetBytes("{\"type\":\"flash\",\"enabled\":true}");

        byte[] f1 = BluetoothRfcommTransport.EncodeFrame(BluetoothRfcommTransport.FrameTypeJpeg, jpegPayload);
        byte[] f2 = BluetoothRfcommTransport.EncodeFrame(BluetoothRfcommTransport.FrameTypeTelemetryJson, telPayload);
        byte[] f3 = BluetoothRfcommTransport.EncodeFrame(BluetoothRfcommTransport.FrameTypeCommandJson, cmdPayload);

        using var ms = new MemoryStream();
        ms.Write(f1);
        ms.Write(f2);
        ms.Write(f3);
        ms.Position = 0;

        OwbtFrame? r1 = await BluetoothRfcommTransport.TryReadFrameAsync(ms);
        OwbtFrame? r2 = await BluetoothRfcommTransport.TryReadFrameAsync(ms);
        OwbtFrame? r3 = await BluetoothRfcommTransport.TryReadFrameAsync(ms);
        OwbtFrame? eof = await BluetoothRfcommTransport.TryReadFrameAsync(ms);

        Assert.NotNull(r1);
        Assert.Equal(BluetoothRfcommTransport.FrameTypeJpeg, r1!.Type);
        Assert.Equal(jpegPayload, r1.Payload);

        Assert.NotNull(r2);
        Assert.Equal(BluetoothRfcommTransport.FrameTypeTelemetryJson, r2!.Type);
        Assert.Equal(telPayload, r2.Payload);

        Assert.NotNull(r3);
        Assert.Equal(BluetoothRfcommTransport.FrameTypeCommandJson, r3!.Type);
        Assert.Equal(cmdPayload, r3.Payload);

        Assert.Null(eof);

        using var badStream = new MemoryStream(Encoding.ASCII.GetBytes("BADM\x01\x00\x00\x02hi"));
        Assert.Null(await BluetoothRfcommTransport.TryReadFrameAsync(badStream));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BluetoothRfcommTransport.EncodeFrame(BluetoothRfcommTransport.FrameTypeJpeg, new byte[BluetoothRfcommTransport.MaxFramePayloadBytes + 1]));
    }

    [Fact]
    public void SettingsService_ConnectionHistory_Upserts_Deduplicates_And_CapsPerMode()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"owlwatch-settings-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempSettings);
            for (int i = 1; i <= 12; i++)
            {
                svc.UpsertHistory(new ConnectionHistoryEntry
                {
                    Mode = "lan",
                    Label = $"Camera {i}",
                    Endpoint = $"192.168.1.{10 + i}:41890",
                    Pin = "482910"
                });
            }

            List<ConnectionHistoryEntry> lanItems = svc.ListHistory("lan");
            Assert.Equal(AppSettings.MaxConnectionHistoryPerMode, lanItems.Count);
            Assert.Equal("192.168.1.22:41890", lanItems[0].Endpoint);

            svc.UpsertHistory(new ConnectionHistoryEntry
            {
                Mode = "lan",
                Label = "Camera 5 Updated",
                Endpoint = "192.168.1.15:41890",
                Pin = "999999"
            });
            lanItems = svc.ListHistory("lan");
            Assert.Equal(AppSettings.MaxConnectionHistoryPerMode, lanItems.Count);
            Assert.Equal("192.168.1.15:41890", lanItems[0].Endpoint);
            Assert.Equal("999999", lanItems[0].Pin);

            svc.ClearHistory("lan");
            Assert.Empty(svc.ListHistory("lan"));
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }

    [Fact]
    public void DpapiTokenStore_RoundTrips_EncryptedCredentials_And_Clears()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"owlwatch-test-{Guid.NewGuid():N}.dat");
        try
        {
            var store = new DpapiTokenStore(tempPath);
            Assert.Null(store.Load());

            var creds = new StoredDeviceCredentials("dev_12345678", "Test PC", "owd_superSecretTokenValue1234567890");
            store.Save(creds);

            byte[] rawFile = File.ReadAllBytes(tempPath);
            string rawText = Encoding.UTF8.GetString(rawFile);
            Assert.DoesNotContain("owd_superSecretTokenValue1234567890", rawText, StringComparison.Ordinal);

            StoredDeviceCredentials? loaded = store.Load();
            Assert.NotNull(loaded);
            Assert.Equal(creds.DeviceId, loaded!.DeviceId);
            Assert.Equal(creds.DeviceName, loaded.DeviceName);
            Assert.Equal(creds.Token, loaded.Token);

            store.Clear();
            Assert.Null(store.Load());
            Assert.False(File.Exists(tempPath));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void LanDiscoveryPacket_Serializes_And_Parses_ValidAnnouncement()
    {
        byte[] datagram = LanDiscoveryService.SerializeAnnouncement("pc-01", "Atölye PC", 41890, "local");
        var peer = LanDiscoveryService.TryParseAnnouncement(datagram, "192.168.1.42", 1700000000000L);

        Assert.NotNull(peer);
        Assert.Equal("pc-01", peer!.Id);
        Assert.Equal("Atölye PC", peer.Name);
        Assert.Equal("192.168.1.42", peer.Ip);
        Assert.Equal(41890, peer.Port);

        Assert.Null(LanDiscoveryService.TryParseAnnouncement(Encoding.UTF8.GetBytes("{\"magic\":\"WRONG\"}"), "192.168.1.42", 1));
    }

    [Fact]
    public void LanDiscovery_Parses_Android_Udp41891_Announce_Payload()
    {
        const long now = 1700000005000L;
        var peer = LanDiscoveryService.TryParseAndroidAnnounce(
            "OWLWATCH_HERE_V1|Owlwatch-1234|41890|Kapalı Ağ FHD",
            "192.168.1.103",
            now);

        Assert.NotNull(peer);
        Assert.Equal("Owlwatch-1234", peer!.Name);
        Assert.Equal("192.168.1.103", peer.Ip);
        Assert.Equal(41890, peer.Port);
        Assert.Equal("Kapalı Ağ FHD", peer.Mode);
        Assert.Equal(now, peer.LastSeenMs);

        byte[] raw = Encoding.UTF8.GetBytes("OWLWATCH_HERE_V1|Owlwatch-1234|41890|Kapalı Ağ FHD");
        var viaUnified = LanDiscoveryService.TryParseAnnouncement(raw, "192.168.1.103", now);
        Assert.NotNull(viaUnified);
        Assert.Equal(41890, viaUnified!.Port);

        Assert.Null(LanDiscoveryService.TryParseAndroidAnnounce("INVALID_PREFIX|Phone|41890|FHD", "192.168.1.103", now));
        Assert.Null(LanDiscoveryService.TryParseAndroidAnnounce("OWLWATCH_HERE_V1|Phone|99999|FHD", "192.168.1.103", now));
    }

    [Fact]
    public void TieneDiagaRelayProtocol_Builds_ProxySafeHeaders_And_Parses_Commands()
    {
        var uri = new Uri("https://projecttienediagadv.net.tr/api/owlwatch/stream/frame");
        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];

        using var req = TieneDiagaRelayService.BuildFramePushRequest(
            uri,
            "owd_testToken1234567890",
            fakeJpeg,
            clientSeq: 17,
            battery: 88,
            charging: true,
            tempC: 36.5,
            flashOn: true,
            mode: "hd");

        Assert.Equal("owd_testToken1234567890", req.Headers.GetValues("X-Owl-Token").Single());
        Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
        Assert.Equal("owd_testToken1234567890", req.Headers.Authorization?.Parameter);
        Assert.Equal("17", req.Headers.GetValues("X-Owl-Client-Seq").Single());

        const string respJson = """
            {"ok":true,"seq":99,"commands":[{"type":"flash","enabled":true,"ts":123},{"type":"quality","preset":"fhd","ts":124},{"type":"unknown"}]}
            """;
        var parsed = TieneDiagaRelayService.ParseFramePushResponse(respJson, rttMs: 42);
        Assert.Equal(99, parsed.Seq);
        Assert.Equal(42, parsed.RttMs);
        Assert.Equal(2, parsed.Commands.Count);
        Assert.Equal("flash", parsed.Commands[0].Type);
        Assert.True(parsed.Commands[0].Enabled);
        Assert.Equal("quality", parsed.Commands[1].Type);
        Assert.Equal("fhd", parsed.Commands[1].Preset);
    }

    [Fact]
    public async Task GitHubOtaVerification_ChecksSemVer_PrefersSetupInstaller_And_DeletesOnSha256Mismatch()
    {
        Assert.True(GitHubOtaService.IsNewerVersion("1.6.0", "v1.7.0"));
        Assert.False(GitHubOtaService.IsNewerVersion("1.7.0", "v1.7.0"));
        Assert.False(GitHubOtaService.IsNewerVersion("1.7.0", "v1.6.9"));

        var preferred = GitHubOtaService.SelectPreferredExeAsset([
            new ReleaseAssetCandidate("Owlwatch-Windows-x64.exe", "https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.7.0/Owlwatch-Windows-x64.exe", 55_000_000),
            new ReleaseAssetCandidate("Owlwatch-Setup-x64.exe", "https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.7.0/Owlwatch-Setup-x64.exe", 52_000_000)
        ]);
        Assert.NotNull(preferred);
        Assert.Equal("Owlwatch-Setup-x64.exe", preferred!.Name);

        var fallback = GitHubOtaService.SelectPreferredExeAsset([
            new ReleaseAssetCandidate("Owlwatch-Windows-x64.exe", "https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.2.0/Owlwatch-Windows-x64.exe", 55_000_000)
        ]);
        Assert.NotNull(fallback);
        Assert.Equal("Owlwatch-Windows-x64.exe", fallback!.Name);

        byte[] payload = Encoding.UTF8.GetBytes("simulated-owlwatch-setup-x64-binary");
        string setupHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string portableHash = new string('a', 64);
        string sums = $"{setupHash}  Owlwatch-Setup-x64.exe\n{portableHash}  Owlwatch-Windows-x64.exe\n";
        Assert.Equal(setupHash, GitHubOtaService.ParseSha256ForAsset(sums, "Owlwatch-Setup-x64.exe"));
        Assert.Equal(portableHash, GitHubOtaService.ParseSha256ForAsset(sums, "Owlwatch-Windows-x64.exe"));

        string manifestJson = $$"""
            {
              "fileName": "Owlwatch-Setup-x64.exe",
              "sha256": "{{setupHash}}",
              "assets": {
                "installer": { "fileName": "Owlwatch-Setup-x64.exe", "sha256": "{{setupHash}}" },
                "portable": { "fileName": "Owlwatch-Windows-x64.exe", "sha256": "{{portableHash}}" }
              }
            }
            """;
        Assert.Equal(setupHash, GitHubOtaService.ParseManifestSha256ForAsset(manifestJson, "Owlwatch-Setup-x64.exe"));
        Assert.Equal(portableHash, GitHubOtaService.ParseManifestSha256ForAsset(manifestJson, "Owlwatch-Windows-x64.exe"));
        Assert.Null(GitHubOtaService.ParseManifestSha256ForAsset(manifestJson, "Other.exe"));

        string tempExe = Path.Combine(Path.GetTempPath(), $"owlwatch-ota-{Guid.NewGuid():N}.exe");
        try
        {
            using (var okStream = new MemoryStream(payload))
            {
                bool ok = await GitHubOtaService.StreamAndVerifySha256Async(okStream, tempExe, setupHash);
                Assert.True(ok);
                Assert.True(File.Exists(tempExe));
            }

            string wrongHash = new string('f', 64);
            using (var badStream = new MemoryStream(payload))
            {
                bool bad = await GitHubOtaService.StreamAndVerifySha256Async(badStream, tempExe, wrongHash);
                Assert.False(bad);
                Assert.False(File.Exists(tempExe));
            }
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }
}
