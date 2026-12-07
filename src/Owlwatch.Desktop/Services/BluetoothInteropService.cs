using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Owlwatch.Desktop.Models;

namespace Owlwatch.Desktop.Services;

public sealed record BluetoothPairResult(bool Initiated, bool OpenedSettings, string Message);

/// <summary>
/// Win32 BluetoothAPIs.dll P/Invoke üzerinden eşleşmiş ve yakındaki gerçek Windows Bluetooth cihazlarını
/// listeler ve eşleştirme başlatır. Bluetooth radyosu yoksa asla çökmez.
/// </summary>
public sealed class BluetoothInteropService
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorNoMoreItems = 259;
    private const uint MitmProtectionNotRequired = 0;

    public IReadOnlyList<BluetoothDeviceInfo> ListPairedDevices()
    {
        return EnumerateDevices(
            returnAuthenticated: true,
            returnRemembered: true,
            returnUnknown: false,
            returnConnected: true,
            issueInquiry: false,
            timeoutMultiplier: 1);
    }

    public Task<IReadOnlyList<BluetoothDeviceInfo>> ScanNearbyDevicesAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<BluetoothDeviceInfo>>(() =>
        {
            if (ct.IsCancellationRequested)
            {
                return Array.Empty<BluetoothDeviceInfo>();
            }

            return EnumerateDevices(
                returnAuthenticated: false,
                returnRemembered: false,
                returnUnknown: true,
                returnConnected: false,
                issueInquiry: true,
                timeoutMultiplier: 4);
        }, ct);
    }

    public Task<BluetoothPairResult> PairDeviceAsync(string macAddress, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (!ParseBluetoothAddress(macAddress, out ulong bthAddr))
            {
                throw new ArgumentException("Geçersiz Bluetooth MAC adresi.");
            }

            if (ct.IsCancellationRequested)
            {
                return new BluetoothPairResult(false, false, "Eşleştirme iptal edildi.");
            }

            try
            {
                var deviceInfo = new BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
                    Address = bthAddr
                };

                uint status = BluetoothAuthenticateDeviceEx(
                    hwndParentIn: IntPtr.Zero,
                    hRadioIn: IntPtr.Zero,
                    pbtdiInout: ref deviceInfo,
                    pbtOobData: IntPtr.Zero,
                    authenticationRequirement: MitmProtectionNotRequired);

                if (status is ErrorSuccess or ErrorNoMoreItems)
                {
                    return new BluetoothPairResult(
                        Initiated: true,
                        OpenedSettings: false,
                        Message: "Bluetooth eşleştirme isteği gönderildi.");
                }
            }
            catch (DllNotFoundException)
            {
                // Fall back to Windows Settings below.
            }
            catch (EntryPointNotFoundException)
            {
                // Fall back to Windows Settings below.
            }
            catch
            {
                // Fall back to Windows Settings below.
            }

            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:bluetooth")
                {
                    UseShellExecute = true
                });
                return new BluetoothPairResult(
                    Initiated: true,
                    OpenedSettings: true,
                    Message: "Windows Bluetooth eşleştirme ayarları açıldı; cihazı listeden onaylayın.");
            }
            catch (Exception ex)
            {
                return new BluetoothPairResult(
                    Initiated: false,
                    OpenedSettings: false,
                    Message: $"Bluetooth eşleştirme başlatılamadı: {ex.Message}");
            }
        }, ct);
    }

    private static IReadOnlyList<BluetoothDeviceInfo> EnumerateDevices(
        bool returnAuthenticated,
        bool returnRemembered,
        bool returnUnknown,
        bool returnConnected,
        bool issueInquiry,
        byte timeoutMultiplier)
    {
        var results = new List<BluetoothDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr findHandle = IntPtr.Zero;

        try
        {
            var searchParams = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = returnAuthenticated,
                fReturnRemembered = returnRemembered,
                fReturnUnknown = returnUnknown,
                fReturnConnected = returnConnected,
                fIssueInquiry = issueInquiry,
                cTimeoutMultiplier = timeoutMultiplier,
                hRadio = IntPtr.Zero
            };

            var deviceInfo = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>()
            };

            findHandle = BluetoothFindFirstDevice(ref searchParams, ref deviceInfo);
            if (findHandle == IntPtr.Zero)
            {
                return results;
            }

            do
            {
                string addrStr = FormatBluetoothAddress(deviceInfo.Address);
                if (!seen.Add(addrStr))
                {
                    continue;
                }

                results.Add(new BluetoothDeviceInfo
                {
                    Name = string.IsNullOrWhiteSpace(deviceInfo.szName)
                        ? addrStr
                        : deviceInfo.szName.Trim(),
                    Address = addrStr,
                    Connected = deviceInfo.fConnected,
                    Authenticated = deviceInfo.fAuthenticated
                });
            }
            while (BluetoothFindNextDevice(findHandle, ref deviceInfo));
        }
        catch (DllNotFoundException)
        {
            return results;
        }
        catch (EntryPointNotFoundException)
        {
            return results;
        }
        catch
        {
            return results;
        }
        finally
        {
            if (findHandle != IntPtr.Zero)
            {
                try
                {
                    BluetoothFindDeviceClose(findHandle);
                }
                catch
                {
                    // Ignore cleanup error.
                }
            }
        }

        return results;
    }

    public static string FormatBluetoothAddress(ulong address)
    {
        byte[] bytes = BitConverter.GetBytes(address);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public static bool ParseBluetoothAddress(string? macAddress, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(macAddress))
        {
            return false;
        }

        string cleaned = macAddress.Trim()
            .Replace(":", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal);

        if (cleaned.Length != 12)
        {
            return false;
        }

        byte[] raw = new byte[8];
        for (int i = 0; i < 6; i++)
        {
            if (!byte.TryParse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }
            raw[5 - i] = b;
        }

        address = BitConverter.ToUInt64(raw, 0);
        return address != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear;
        public ushort wMonth;
        public ushort wDayOfWeek;
        public ushort wDay;
        public ushort wHour;
        public ushort wMinute;
        public ushort wSecond;
        public ushort wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(
        ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(
        IntPtr hFind,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern uint BluetoothAuthenticateDeviceEx(
        IntPtr hwndParentIn,
        IntPtr hRadioIn,
        ref BLUETOOTH_DEVICE_INFO pbtdiInout,
        IntPtr pbtOobData,
        uint authenticationRequirement);
}
