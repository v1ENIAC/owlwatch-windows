using System.Runtime.InteropServices;
using Owlwatch.Desktop.Models;

namespace Owlwatch.Desktop.Services;

/// <summary>
/// Win32 BluetoothAPIs.dll P/Invoke üzerinden eşleşmiş gerçek Windows Bluetooth cihazlarını listeler.
/// Bluetooth radyosu yoksa boş liste döner (asla çökmez).
/// </summary>
public sealed class BluetoothInteropService
{
    public IReadOnlyList<BluetoothDeviceInfo> ListPairedDevices()
    {
        var results = new List<BluetoothDeviceInfo>();
        IntPtr findHandle = IntPtr.Zero;

        try
        {
            var searchParams = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 1,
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
                results.Add(new BluetoothDeviceInfo
                {
                    Name = string.IsNullOrWhiteSpace(deviceInfo.szName)
                        ? FormatBluetoothAddress(deviceInfo.Address)
                        : deviceInfo.szName.Trim(),
                    Address = FormatBluetoothAddress(deviceInfo.Address),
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
}
