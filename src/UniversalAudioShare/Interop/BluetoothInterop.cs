using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UniversalAudioShare.Interop
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct BLUETOOTH_DEVICE_SEARCH_PARAMS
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

    [StructLayout(LayoutKind.Sequential)]
    internal struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct BLUETOOTH_DEVICE_INFO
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

    internal class PairedBluetoothDevice
    {
        public string Name { get; set; }
        public ulong Address { get; set; }
        public bool IsConnected { get; set; }
    }

    /// <summary>
    /// Wraps Windows BluetoothApis.dll for querying paired devices and toggling Audio Sink (A2DP) / Hands-Free services.
    /// </summary>
    internal static class BluetoothInterop
    {
        public static readonly Guid AudioSinkServiceGuid = new Guid("0000110b-0000-1000-8000-00805f9b34fb");
        public static readonly Guid HandsfreeServiceGuid = new Guid("0000111e-0000-1000-8000-00805f9b34fb");

        [DllImport("BluetoothApis.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothApis.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern uint BluetoothSetServiceState(
            IntPtr hRadio,
            ref BLUETOOTH_DEVICE_INFO pbtdi,
            ref Guid pGuidService,
            uint dwServiceFlags);

        private const uint BLUETOOTH_SERVICE_DISABLE = 0x00;
        private const uint BLUETOOTH_SERVICE_ENABLE = 0x01;

        public static List<PairedBluetoothDevice> GetPairedDevices()
        {
            var list = new List<PairedBluetoothDevice>();
            try
            {
                var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
                {
                    dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS)),
                    fReturnAuthenticated = true,
                    fReturnRemembered = true,
                    fReturnConnected = true,
                    fReturnUnknown = false,
                    fIssueInquiry = false,
                    cTimeoutMultiplier = 1,
                    hRadio = IntPtr.Zero
                };

                var info = new BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO))
                };

                IntPtr handle = BluetoothFindFirstDevice(ref sp, ref info);
                if (handle == IntPtr.Zero) return list;

                try
                {
                    do
                    {
                        if (!string.IsNullOrWhiteSpace(info.szName))
                        {
                            list.Add(new PairedBluetoothDevice
                            {
                                Name = info.szName.Trim(),
                                Address = info.Address,
                                IsConnected = info.fConnected
                            });
                        }
                    } while (BluetoothFindNextDevice(handle, ref info));
                }
                finally
                {
                    BluetoothFindDeviceClose(handle);
                }
            }
            catch
            {
                // Sandboxed or restricted contexts may return access denied; degrade gracefully.
            }
            return list;
        }

        public static bool TrySetAudioServiceState(ulong address, bool enable, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (address == 0)
            {
                errorMessage = "Bluetooth device address unavailable. Use Windows Bluetooth settings to connect.";
                return false;
            }

            try
            {
                var info = new BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)),
                    Address = address
                };

                Guid a2dp = AudioSinkServiceGuid;
                uint flags = enable ? BLUETOOTH_SERVICE_ENABLE : BLUETOOTH_SERVICE_DISABLE;
                uint res = BluetoothSetServiceState(IntPtr.Zero, ref info, ref a2dp, flags);
                if (res == 0)
                {
                    return true;
                }

                // Also try Hands-Free service when disabling so device disconnects cleanly
                if (!enable)
                {
                    Guid hfp = HandsfreeServiceGuid;
                    uint resHfp = BluetoothSetServiceState(IntPtr.Zero, ref info, ref hfp, flags);
                    if (resHfp == 0) return true;
                }

                errorMessage = string.Format("Windows returned code {0}. If the headphone is asleep or paired elsewhere, power it on or connect via Windows Bluetooth Settings.", res);
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static void OpenWindowsBluetoothSettings()
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
            }
            catch
            {
                // Ignore if shell launch fails
            }
        }
    }
}
