using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UniversalAudioShare.Engine;
using UniversalAudioShare.Interop;
using UniversalAudioShare.Models;
using UniversalAudioShare.Themes;

namespace UniversalAudioShare
{
    public partial class MainWindow : Window
    {
        private readonly AudioDeviceManager _deviceManager;
        private readonly AudioSharingEngine _engine;
        private readonly ObservableCollection<AudioDeviceInfo> _devices = new ObservableCollection<AudioDeviceInfo>();
        private readonly DispatcherTimer _refreshDebounceTimer;
        private readonly HashSet<string> _rememberedSelectionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public MainWindow()
        {
            InitializeComponent();
            ThemeManager.ApplyTheme(false);

            DevicesList.ItemsSource = _devices;

            _deviceManager = new AudioDeviceManager();
            _engine = new AudioSharingEngine(_deviceManager);

            _deviceManager.DevicesChanged += OnSystemDevicesChanged;
            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.ErrorOccurred += OnEngineErrorOccurred;
            _engine.SessionStopped += OnEngineSessionStopped;

            _refreshDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _refreshDebounceTimer.Tick += (s, e) =>
            {
                _refreshDebounceTimer.Stop();
                RefreshDevices();
            };

            Loaded += (s, e) => RefreshDevices();
            Closing += MainWindow_Closing;
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            _refreshDebounceTimer.Stop();
            _deviceManager.DevicesChanged -= OnSystemDevicesChanged;
            _engine.Dispose();
            _deviceManager.Dispose();
        }

        private void OnSystemDevicesChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshDebounceTimer.Stop();
                _refreshDebounceTimer.Start();
            }));
        }

        private void OnEngineStatusChanged(string status)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusBadgeText.Text = status;
                UpdateControlsState();
            }));
        }

        private void OnEngineErrorOccurred(string msg)
        {
            Dispatcher.BeginInvoke(new Action(() => ShowNotice(msg)));
        }

        private void OnEngineSessionStopped()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusBadgeText.Text = "Stopped";
                EngineModeText.Text = "Engine: Idle";
                UpdateControlsState();
            }));
        }

        private void RefreshDevices()
        {
            var previousState = new Dictionary<string, AudioDeviceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in _devices)
            {
                previousState[existing.Id] = existing;
                if (existing.IsSelected)
                {
                    _rememberedSelectionIds.Add(existing.Id);
                }
            }

            var latest = _deviceManager.EnumerateOutputDevices();
            _devices.Clear();

            int selectedCount = 0;
            foreach (var dev in latest)
            {
                AudioDeviceInfo prev;
                if (previousState.TryGetValue(dev.Id, out prev))
                {
                    dev.Volume = prev.Volume;
                    dev.BassBoost = prev.BassBoost;
                    dev.IsMuted = prev.IsMuted;
                    dev.DelayMs = prev.DelayMs;
                    dev.IsActiveInSession = prev.IsActiveInSession;
                    dev.IsMirrorSource = prev.IsMirrorSource;
                    if (prev.IsActiveInSession)
                    {
                        dev.StatusText = prev.StatusText;
                    }
                    if (dev.IsAvailable && (prev.IsSelected || _rememberedSelectionIds.Contains(dev.Id)) && selectedCount < AudioSharingEngine.MaxSelectedDevices)
                    {
                        dev.IsSelected = true;
                        selectedCount++;
                    }
                }
                else if (dev.IsAvailable && _rememberedSelectionIds.Contains(dev.Id) && selectedCount < AudioSharingEngine.MaxSelectedDevices)
                {
                    dev.IsSelected = true;
                    selectedCount++;
                }

                _devices.Add(dev);
            }

            _engine.SyncDeviceReferences(_devices);
            UpdateSelectedCount();
        }

        private List<AudioDeviceInfo> GetSelectedDevices()
        {
            var list = new List<AudioDeviceInfo>();
            foreach (var d in _devices)
            {
                if (d.IsSelected && d.IsAvailable)
                {
                    list.Add(d);
                }
            }
            return list;
        }

        private void UpdateSelectedCount()
        {
            int count = 0;
            foreach (var d in _devices)
            {
                if (d.IsSelected) count++;
            }
            SelectedCountText.Text = string.Format("Selected: {0} / {1}", count, AudioSharingEngine.MaxSelectedDevices);
        }

        private void UpdateControlsState()
        {
            bool running = _engine.IsRunning;
            StartBtn.IsEnabled = !running;
            StopBtn.IsEnabled = running;
            PauseResumeBtn.IsEnabled = running;
            PauseResumeBtn.Content = _engine.IsPaused ? "Resume" : "Pause";

            if (running)
            {
                string capMode = _engine.UsingProcessLoopback ? "Win11 Process Loopback" : "WASAPI Endpoint Loopback";
                EngineModeText.Text = string.Format("Engine: {0} ({1} active)", capMode, _engine.ActiveOutputCount);
            }
            else
            {
                EngineModeText.Text = "Engine: Idle";
            }
        }

        private void ShowNotice(string text)
        {
            NoticeText.Text = text;
            NoticeBanner.Visibility = Visibility.Visible;
        }

        private void DismissNoticeBtn_Click(object sender, RoutedEventArgs e)
        {
            NoticeBanner.Visibility = Visibility.Collapsed;
        }

        private void DeviceCheckBox_Click(object sender, RoutedEventArgs e)
        {
            var cb = sender as CheckBox;
            var dev = cb != null ? cb.DataContext as AudioDeviceInfo : null;
            if (dev == null) return;

            int count = 0;
            foreach (var d in _devices)
            {
                if (d.IsSelected) count++;
            }

            if (count > AudioSharingEngine.MaxSelectedDevices)
            {
                dev.IsSelected = false;
                ShowNotice(string.Format("Maximum {0} output devices can be selected simultaneously.", AudioSharingEngine.MaxSelectedDevices));
                UpdateSelectedCount();
                return;
            }

            if (dev.IsSelected) _rememberedSelectionIds.Add(dev.Id);
            else _rememberedSelectionIds.Remove(dev.Id);
            NoticeBanner.Visibility = Visibility.Collapsed;
            UpdateSelectedCount();

            if (_engine.IsRunning)
            {
                var updated = GetSelectedDevices();
                _engine.Stop();
                if (updated.Count > 0)
                {
                    string err;
                    if (!_engine.Start(updated, out err)) ShowNotice(err);
                }
                UpdateControlsState();
            }
        }

        private void StartBtn_Click(object sender, RoutedEventArgs e)
        {
            NoticeBanner.Visibility = Visibility.Collapsed;
            var selected = GetSelectedDevices();
            if (selected.Count == 0)
            {
                ShowNotice("Please select 2 or 3 connected audio output devices first.");
                return;
            }

            string err;
            if (!_engine.Start(selected, out err))
            {
                ShowNotice(err);
                return;
            }

            if (selected.Count == 1)
            {
                ShowNotice("Sharing started on 1 device. Select 2 or 3 devices for multi-device sharing.");
            }

            UpdateControlsState();
        }

        private void StopBtn_Click(object sender, RoutedEventArgs e)
        {
            _engine.Stop();
            UpdateControlsState();
        }

        private void PauseResumeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!_engine.IsRunning) return;
            if (_engine.IsPaused)
            {
                _engine.Resume();
            }
            else
            {
                _engine.Pause();
            }
            UpdateControlsState();
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshDevices();
        }

        private void MasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MasterVolumeLabel == null || _engine == null) return;
            int pct = (int)Math.Round(MasterVolumeSlider.Value);
            MasterVolumeLabel.Text = pct + "%";
            _engine.MasterVolume = (float)(MasterVolumeSlider.Value / 100.0);
        }

        private void DeviceBassSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            var slider = sender as Slider;
            var dev = slider != null ? slider.Tag as AudioDeviceInfo : null;
            if (dev != null)
            {
                dev.BassBoost = (float)slider.Value;
            }
        }

        private void DeviceVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            var slider = sender as Slider;
            var dev = slider != null ? slider.Tag as AudioDeviceInfo : null;
            if (dev != null && _engine != null)
            {
                dev.Volume = (float)slider.Value;
                _engine.NotifyDeviceVolumeChanged(dev);
            }
        }

        private void DeviceMuteBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as System.Windows.Controls.Primitives.ToggleButton;
            var dev = btn != null ? btn.Tag as AudioDeviceInfo : null;
            if (dev != null && _engine != null)
            {
                dev.IsMuted = (btn.IsChecked == true);
                _engine.NotifyDeviceVolumeChanged(dev);
            }
        }

        private void DelayMinusBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as FrameworkElement;
            var dev = btn != null ? btn.Tag as AudioDeviceInfo : null;
            if (dev == null) return;
            if (dev.IsMirrorSource)
            {
                ShowNotice("Default Source plays directly from Windows without artificial delay. Adjust delay on the secondary output(s).");
                return;
            }
            dev.DelayMs = Math.Max(0, dev.DelayMs - 10);
        }

        private void DelayPlusBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as FrameworkElement;
            var dev = btn != null ? btn.Tag as AudioDeviceInfo : null;
            if (dev == null) return;
            if (dev.IsMirrorSource)
            {
                ShowNotice("Default Source plays directly from Windows without artificial delay. Adjust delay on the secondary output(s).");
                return;
            }
            dev.DelayMs = Math.Min(500, dev.DelayMs + 10);
        }

        private void ConnectDeviceBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as FrameworkElement;
            var dev = btn != null ? btn.Tag as AudioDeviceInfo : null;
            if (dev == null) return;

            if (dev.TransportType != AudioTransportType.Bluetooth)
            {
                RefreshDevices();
                return;
            }

            dev.StatusText = "Connecting...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err;
                bool ok = BluetoothInterop.TrySetAudioServiceState(dev.BluetoothAddress, true, out err);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ok)
                    {
                        dev.StatusText = dev.IsAvailable ? "Ready" : "Disconnected";
                        ShowNotice("Could not auto-connect " + dev.Name + ": " + err);
                    }
                    else
                    {
                        RefreshDevices();
                    }
                }));
            });
        }

        private void DisconnectDeviceBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as FrameworkElement;
            var dev = btn != null ? btn.Tag as AudioDeviceInfo : null;
            if (dev == null) return;

            dev.IsSelected = false;
            _rememberedSelectionIds.Remove(dev.Id);
            UpdateSelectedCount();

            if (_engine.IsRunning && dev.IsActiveInSession)
            {
                // Mute/remove cleanly or restart remaining devices if user removes mid-session
                var remaining = GetSelectedDevices();
                _engine.Stop();
                if (remaining.Count > 0)
                {
                    string err;
                    if (!_engine.Start(remaining, out err)) ShowNotice(err);
                }
                UpdateControlsState();
            }

            if (dev.TransportType == AudioTransportType.Bluetooth && dev.CanConnectBluetooth && dev.IsAvailable)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string err;
                    BluetoothInterop.TrySetAudioServiceState(dev.BluetoothAddress, false, out err);
                    Dispatcher.BeginInvoke(new Action(RefreshDevices));
                });
            }
        }

        private void BluetoothSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            BluetoothInterop.OpenWindowsBluetoothSettings();
        }

        private void ThemeToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            bool nextDark = !ThemeManager.IsDarkMode;
            ThemeManager.ApplyTheme(nextDark);
            ThemeToggleBtn.Content = nextDark ? "Light Mode" : "Dark Mode";
        }
    }
}
