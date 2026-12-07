using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UniversalAudioShare.Interop;
using UniversalAudioShare.Models;

namespace UniversalAudioShare.Engine
{
    internal class AudioDeviceManager : IMMNotificationClient, IDisposable
    {
        private IMMDeviceEnumerator _enumerator;
        private bool _registeredCallback;
        private bool _disposed;

        public event Action DevicesChanged;

        public AudioDeviceManager()
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr = _enumerator.RegisterEndpointNotificationCallback(this);
            _registeredCallback = (hr == 0);
        }

        public string GetDefaultRenderDeviceId()
        {
            if (_enumerator == null) return string.Empty;
            IMMDevice defDev;
            if (_enumerator.GetDefaultAudioEndpoint(AudioConstants.eRender, AudioConstants.eMultimedia, out defDev) == 0 && defDev != null)
            {
                string id;
                defDev.GetId(out id);
                Marshal.ReleaseComObject(defDev);
                return id ?? string.Empty;
            }
            return string.Empty;
        }

        public List<AudioDeviceInfo> EnumerateOutputDevices()
        {
            var result = new List<AudioDeviceInfo>();
            if (_enumerator == null) return result;

            string defaultId = GetDefaultRenderDeviceId();
            var pairedBt = BluetoothInterop.GetPairedDevices();

            IMMDeviceCollection col;
            int mask = AudioConstants.DEVICE_STATE_ACTIVE | AudioConstants.DEVICE_STATE_UNPLUGGED | AudioConstants.DEVICE_STATE_DISABLED;
            if (_enumerator.EnumAudioEndpoints(AudioConstants.eRender, mask, out col) != 0 || col == null)
            {
                return result;
            }

            try
            {
                int count;
                col.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IMMDevice dev;
                    if (col.Item(i, out dev) != 0 || dev == null) continue;
                    try
                    {
                        var info = BuildDeviceInfo(dev, defaultId, pairedBt);
                        if (info != null)
                        {
                            result.Add(info);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(dev);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(col);
            }

            // Sort: Active first, Default first within active, then Wired/Bluetooth by name
            result.Sort((a, b) =>
            {
                int availCmp = b.IsAvailable.CompareTo(a.IsAvailable);
                if (availCmp != 0) return availCmp;
                int defCmp = b.IsDefault.CompareTo(a.IsDefault);
                if (defCmp != 0) return defCmp;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return result;
        }

        private AudioDeviceInfo BuildDeviceInfo(IMMDevice dev, string defaultId, List<PairedBluetoothDevice> pairedBt)
        {
            string id;
            dev.GetId(out id);

            int state;
            dev.GetState(out state);

            IPropertyStore props;
            if (dev.OpenPropertyStore(AudioConstants.STGM_READ, out props) != 0 || props == null)
            {
                return null;
            }

            string friendlyName;
            string desc;
            string adapter;
            string enumeratorName;
            try
            {
                friendlyName = NativeMethods.ReadStringProperty(props, AudioConstants.PKEY_Device_FriendlyName);
                desc = NativeMethods.ReadStringProperty(props, AudioConstants.PKEY_Device_DeviceDesc);
                adapter = NativeMethods.ReadStringProperty(props, AudioConstants.PKEY_DeviceInterface_FriendlyName);
                enumeratorName = NativeMethods.ReadStringProperty(props, AudioConstants.PKEY_Device_EnumeratorName);
            }
            finally
            {
                Marshal.ReleaseComObject(props);
            }

            if (string.IsNullOrWhiteSpace(friendlyName))
            {
                friendlyName = !string.IsNullOrWhiteSpace(desc) ? desc : "Audio Output";
            }

            var transport = ClassifyTransport(enumeratorName, adapter, friendlyName);
            var connState = MapState(state);

            int sampleRate = 0;
            int channels = 0;
            int bits = 0;
            double defPeriodMs = 0;
            double estLatencyMs = 0;

            float initialVol = AudioDeviceInfo.DefaultVolume;
            if (connState == EndpointConnectionState.Active)
            {
                object acObj;
                Guid iid = AudioConstants.IID_IAudioClient;
                if (dev.Activate(ref iid, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out acObj) == 0 && acObj != null)
                {
                    var ac = (IAudioClient)acObj;
                    try
                    {
                        IntPtr fmtPtr;
                        if (ac.GetMixFormat(out fmtPtr) == 0 && fmtPtr != null && fmtPtr != IntPtr.Zero)
                        {
                            var fmt = AudioStreamFormat.FromWaveFormatPtr(fmtPtr);
                            sampleRate = fmt.SampleRate;
                            channels = fmt.Channels;
                            bits = fmt.BitsPerSample;
                            Marshal.FreeCoTaskMem(fmtPtr);
                        }

                        long defPer, minPer;
                        if (ac.GetDevicePeriod(out defPer, out minPer) == 0)
                        {
                            defPeriodMs = defPer / 10000.0;
                            estLatencyMs = defPeriodMs * 3.0; // Base shared-mode render target latency (~30ms)
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(ac);
                    }
                }
            }

            if (transport == AudioTransportType.Bluetooth && estLatencyMs > 0)
            {
                // Bluetooth A2DP hardware/radio codec latency is typically ~120-180ms beyond OS WASAPI buffer
                estLatencyMs += 130.0;
            }

            ulong btAddr = 0;
            bool canConnectBt = false;
            if (transport == AudioTransportType.Bluetooth && pairedBt.Count > 0)
            {
                string cleanName = friendlyName.Replace("Headphones (", "").Replace("Headset (", "").TrimEnd(')');
                foreach (var bt in pairedBt)
                {
                    if (friendlyName.IndexOf(bt.Name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        bt.Name.IndexOf(cleanName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        btAddr = bt.Address;
                        canConnectBt = true;
                        break;
                    }
                }
            }

            return new AudioDeviceInfo
            {
                Id = id,
                Name = friendlyName,
                AdapterName = adapter,
                EnumeratorName = enumeratorName,
                TransportType = transport,
                ConnectionState = connState,
                IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                SampleRate = sampleRate,
                Channels = channels,
                BitsPerSample = bits,
                DefaultPeriodMs = defPeriodMs,
                EstimatedLatencyMs = estLatencyMs,
                BluetoothAddress = btAddr,
                CanConnectBluetooth = canConnectBt,
                Volume = initialVol,
                StatusText = connState == EndpointConnectionState.Active ? "Ready" : "Disconnected"
            };
        }

        private static AudioTransportType ClassifyTransport(string enumeratorName, string adapter, string friendlyName)
        {
            string enumUpper = (enumeratorName ?? string.Empty).ToUpperInvariant();
            string combined = ((adapter ?? string.Empty) + " " + (friendlyName ?? string.Empty)).ToUpperInvariant();

            if (enumUpper.StartsWith("BTH") || combined.Contains("BLUETOOTH"))
            {
                return AudioTransportType.Bluetooth;
            }

            if (combined.Contains("HDMI") || combined.Contains("DISPLAYPORT") || combined.Contains("NVIDIA") || combined.Contains("AMD HIGH DEFINITION"))
            {
                return AudioTransportType.DisplayOrDigital;
            }

            return AudioTransportType.Wired;
        }

        private static EndpointConnectionState MapState(int state)
        {
            if (state == AudioConstants.DEVICE_STATE_ACTIVE) return EndpointConnectionState.Active;
            if (state == AudioConstants.DEVICE_STATE_DISABLED) return EndpointConnectionState.Disabled;
            if (state == AudioConstants.DEVICE_STATE_UNPLUGGED) return EndpointConnectionState.Disconnected;
            return EndpointConnectionState.NotPresent;
        }

        public IMMDevice GetDeviceById(string deviceId)
        {
            if (_enumerator == null || string.IsNullOrEmpty(deviceId)) return null;
            IMMDevice dev;
            if (_enumerator.GetDevice(deviceId, out dev) == 0)
            {
                return dev;
            }
            return null;
        }

        public int OnDeviceStateChanged(string pwstrDeviceId, int dwNewState)
        {
            RaiseDevicesChanged();
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            RaiseDevicesChanged();
            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            RaiseDevicesChanged();
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
        {
            if (flow == AudioConstants.eRender)
            {
                RaiseDevicesChanged();
            }
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            return 0;
        }

        private void RaiseDevicesChanged()
        {
            var handler = DevicesChanged;
            if (handler != null) handler();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_enumerator != null)
            {
                if (_registeredCallback)
                {
                    try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                }
                Marshal.ReleaseComObject(_enumerator);
                _enumerator = null;
            }
        }
    }
}
