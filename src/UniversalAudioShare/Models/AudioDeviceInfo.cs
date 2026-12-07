using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace UniversalAudioShare.Models
{
    public enum AudioTransportType
    {
        Wired,
        Bluetooth,
        DisplayOrDigital
    }

    public enum EndpointConnectionState
    {
        Active,
        Disconnected,
        Disabled,
        NotPresent
    }

    /// <summary>
    /// Represents a Windows audio output endpoint and its live sharing/playback controls.
    /// </summary>
    public class AudioDeviceInfo : INotifyPropertyChanged
    {
        public const float DefaultVolume = 0.20f;

        private bool _isSelected;
        private bool _isDefault;
        private bool _isMuted;
        private float _volume = DefaultVolume;
        private float _bassBoost = 0.0f;
        private int _delayMs;
        private double _estimatedLatencyMs;
        private string _statusText = "Ready";
        private EndpointConnectionState _connectionState;
        private bool _isActiveInSession;
        private bool _isMirrorSource;

        public string Id { get; set; }
        public string Name { get; set; }
        public string AdapterName { get; set; }
        public string EnumeratorName { get; set; }
        public AudioTransportType TransportType { get; set; }
        public int SampleRate { get; set; }
        public int Channels { get; set; }
        public int BitsPerSample { get; set; }
        public double DefaultPeriodMs { get; set; }
        public ulong BluetoothAddress { get; set; }
        public bool CanConnectBluetooth { get; set; }

        public EndpointConnectionState ConnectionState
        {
            get { return _connectionState; }
            set
            {
                if (_connectionState != value)
                {
                    _connectionState = value;
                    OnPropertyChanged();
                    OnPropertyChanged("IsAvailable");
                    OnPropertyChanged("ConnectionBadge");
                    OnPropertyChanged("ShowConnectButton");
                }
            }
        }

        public bool IsAvailable
        {
            get { return _connectionState == EndpointConnectionState.Active; }
        }

        public bool ShowConnectButton
        {
            get { return CanConnectBluetooth && !IsAvailable; }
        }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsDefault
        {
            get { return _isDefault; }
            set
            {
                if (_isDefault != value)
                {
                    _isDefault = value;
                    OnPropertyChanged();
                    OnPropertyChanged("DefaultBadge");
                }
            }
        }

        public float Volume
        {
            get { return _volume; }
            set
            {
                float clamped = Math.Max(0f, Math.Min(1.5f, value));
                if (Math.Abs(_volume - clamped) > 0.0001f)
                {
                    _volume = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged("VolumePercent");
                }
            }
        }

        public int VolumePercent
        {
            get { return (int)Math.Round(_volume * 100.0); }
        }

        public float BassBoost
        {
            get { return _bassBoost; }
            set
            {
                float clamped = Math.Max(0f, Math.Min(1f, value));
                if (Math.Abs(_bassBoost - clamped) > 0.0001f)
                {
                    _bassBoost = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged("BassBoostLabel");
                }
            }
        }

        public string BassBoostLabel
        {
            get
            {
                if (_bassBoost < 0.01f) return "Default";
                return string.Format("+{0:0.#} dB", _bassBoost * 12.0);
            }
        }

        public bool CanEditBass
        {
            get { return !_isMirrorSource; }
        }

        public bool CanEditGain
        {
            get { return !_isMirrorSource; }
        }

        public bool IsMuted
        {
            get { return _isMuted; }
            set
            {
                if (_isMuted != value)
                {
                    _isMuted = value;
                    OnPropertyChanged();
                }
            }
        }

        public int DelayMs
        {
            get { return _delayMs; }
            set
            {
                int clamped = Math.Max(0, Math.Min(500, value));
                if (_delayMs != clamped)
                {
                    _delayMs = clamped;
                    OnPropertyChanged();
                }
            }
        }

        public double EstimatedLatencyMs
        {
            get { return _estimatedLatencyMs; }
            set
            {
                if (Math.Abs(_estimatedLatencyMs - value) > 0.05)
                {
                    _estimatedLatencyMs = value;
                    OnPropertyChanged();
                    OnPropertyChanged("LatencyDisplay");
                }
            }
        }

        public string StatusText
        {
            get { return _statusText; }
            set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsActiveInSession
        {
            get { return _isActiveInSession; }
            set
            {
                if (_isActiveInSession != value)
                {
                    _isActiveInSession = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsMirrorSource
        {
            get { return _isMirrorSource; }
            set
            {
                if (_isMirrorSource != value)
                {
                    _isMirrorSource = value;
                    OnPropertyChanged();
                    OnPropertyChanged("LatencyDisplay");
                    OnPropertyChanged("CanEditBass");
                    OnPropertyChanged("CanEditGain");
                }
            }
        }

        public string TransportLabel
        {
            get
            {
                switch (TransportType)
                {
                    case AudioTransportType.Bluetooth: return "Bluetooth";
                    case AudioTransportType.DisplayOrDigital: return "Digital/HDMI";
                    default: return "Wired";
                }
            }
        }

        public string ConnectionBadge
        {
            get
            {
                switch (_connectionState)
                {
                    case EndpointConnectionState.Active: return "Connected";
                    case EndpointConnectionState.Disconnected: return "Disconnected";
                    case EndpointConnectionState.Disabled: return "Disabled";
                    default: return "Unavailable";
                }
            }
        }

        public string DefaultBadge
        {
            get { return _isDefault ? "Default" : ""; }
        }

        public string FormatSummary
        {
            get
            {
                if (SampleRate <= 0) return "";
                return string.Format("{0:0.#} kHz · {1}ch", SampleRate / 1000.0, Channels);
            }
        }

        public string LatencyDisplay
        {
            get
            {
                if (_isMirrorSource) return "Direct (0 ms added)";
                if (_estimatedLatencyMs <= 0.1) return "--";
                return string.Format("~{0:0} ms", _estimatedLatencyMs + _delayMs);
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string name = null)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }
}
