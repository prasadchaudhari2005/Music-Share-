using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UniversalAudioShare.Interop;
using UniversalAudioShare.Models;

namespace UniversalAudioShare.Engine
{
    internal class ProcessLoopbackCompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Completed = new ManualResetEventSlim(false);
        public int ActivationHr;
        public object ActivatedObject;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            if (activateOperation != null)
            {
                activateOperation.GetActivateResult(out ActivationHr, out ActivatedObject);
            }
            Completed.Set();
            return 0;
        }
    }

    /// <summary>
    /// Captures Windows system audio via Process Loopback (with standard WASAPI loopback fallback)
    /// and fans out the stream simultaneously to up to 3 output endpoints.
    /// </summary>
    internal class AudioSharingEngine : IDisposable
    {
        public const int MaxSelectedDevices = 3;

        private readonly AudioDeviceManager _deviceManager;
        private readonly object _workersLock = new object();
        private readonly List<OutputStreamWorker> _workers = new List<OutputStreamWorker>();

        private Thread _captureThread;
        private volatile bool _isRunning;
        private volatile bool _isPaused;
        private volatile float _masterVolume = 1.0f;

        private AudioDeviceInfo _mirrorSourceDevice;

        private long _capturedPacketCount;
        private bool _usingProcessLoopback;

        public bool IsRunning { get { return _isRunning; } }
        public bool IsPaused { get { return _isPaused; } }
        public bool UsingProcessLoopback { get { return _usingProcessLoopback; } }
        public long CapturedPacketCount { get { return Interlocked.Read(ref _capturedPacketCount); } }

        public int ActiveOutputCount
        {
            get
            {
                lock (_workersLock)
                {
                    return _workers.Count + (_mirrorSourceDevice != null ? 1 : 0);
                }
            }
        }

        public long GetTotalRenderedFrames()
        {
            long sum = 0;
            lock (_workersLock)
            {
                foreach (var w in _workers)
                {
                    sum += w.TotalFramesRendered;
                }
            }
            return sum;
        }

        public float MasterVolume
        {
            get { return _masterVolume; }
            set
            {
                _masterVolume = Math.Max(0f, Math.Min(1f, value));
            }
        }

        public event Action<string> StatusChanged;
        public event Action<string> ErrorOccurred;
        public event Action SessionStopped;

        public AudioSharingEngine(AudioDeviceManager deviceManager)
        {
            _deviceManager = deviceManager;
        }

        public bool Start(IList<AudioDeviceInfo> selectedDevices, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (_isRunning)
            {
                Stop();
            }

            if (selectedDevices == null || selectedDevices.Count == 0)
            {
                errorMessage = "Select at least 1 audio output device (2-3 recommended for sharing).";
                return false;
            }

            if (selectedDevices.Count > MaxSelectedDevices)
            {
                errorMessage = string.Format("You can select up to {0} audio devices simultaneously.", MaxSelectedDevices);
                return false;
            }

            var activeDevices = new List<AudioDeviceInfo>();
            foreach (var d in selectedDevices)
            {
                if (d != null && d.IsAvailable)
                {
                    activeDevices.Add(d);
                }
            }

            if (activeDevices.Count == 0)
            {
                errorMessage = "None of the selected devices are currently connected/active.";
                return false;
            }

            string defaultId = _deviceManager.GetDefaultRenderDeviceId();
            _isPaused = false;
            Interlocked.Exchange(ref _capturedPacketCount, 0);

            // Create, start, and pump the capture COM client strictly inside the MTA capture thread
            // so Process_Loopback COM proxies never cross STA/MTA apartment boundaries.
            var captureInitDone = new ManualResetEventSlim(false);
            var workersReady = new ManualResetEventSlim(false);
            bool captureCreateOk = false;
            bool processLoopback = false;
            AudioStreamFormat captureFmt = default(AudioStreamFormat);
            string capErr = string.Empty;
            int abortCapture = 0;
            int captureStartHr = 0;

            _isRunning = true;
            _captureThread = new Thread(() =>
            {
                IAudioClient captureClient = null;
                IAudioCaptureClient captureService = null;
                try
                {
                    captureCreateOk = TryCreateCaptureClient(defaultId, out captureClient, out captureService, out captureFmt, out processLoopback, out capErr);
                    captureInitDone.Set();

                    workersReady.Wait();
                    if (!captureCreateOk || Interlocked.CompareExchange(ref abortCapture, 0, 0) != 0 || !_isRunning)
                    {
                        ReleaseCaptureObjects(captureClient, captureService);
                        return;
                    }

                    captureStartHr = captureClient.Start();
                    if (captureStartHr != 0)
                    {
                        ReleaseCaptureObjects(captureClient, captureService);
                        RaiseError(string.Format("Failed to start system audio capture (0x{0:X8}).", captureStartHr));
                        ThreadPool.QueueUserWorkItem(_ => Stop());
                        return;
                    }

                    CaptureLoop(captureClient, captureService, captureFmt);
                }
                finally
                {
                    captureInitDone.Set();
                }
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "WasapiLoopbackCapture"
            };
            _captureThread.SetApartmentState(ApartmentState.MTA);
            _captureThread.Start();

            captureInitDone.Wait();
            captureInitDone.Dispose();

            if (!captureCreateOk)
            {
                _isRunning = false;
                Interlocked.Exchange(ref abortCapture, 1);
                workersReady.Set();
                _captureThread.Join(1000);
                _captureThread = null;
                workersReady.Dispose();
                errorMessage = capErr;
                return false;
            }

            _usingProcessLoopback = processLoopback;

            // Partition selected devices into Default Mirror Source (prevents double-audio echo) and WASAPI Render Workers
            _mirrorSourceDevice = null;
            var workerErrors = new List<string>();
            var startedWorkers = new List<OutputStreamWorker>();

            foreach (var dev in activeDevices)
            {
                bool isCurrentDefault = string.Equals(dev.Id, defaultId, StringComparison.OrdinalIgnoreCase);
                if (isCurrentDefault && _mirrorSourceDevice == null)
                {
                    _mirrorSourceDevice = dev;
                    dev.IsMirrorSource = true;
                    dev.IsActiveInSession = true;
                    dev.StatusText = "Streaming (Default Source)";
                    continue;
                }

                dev.IsMirrorSource = false;
                var worker = new OutputStreamWorker(
                    dev,
                    captureFmt.SampleRate,
                    () => _masterVolume,
                    () => _isPaused);

                worker.Faulted += OnWorkerFaulted;

                string wErr;
                if (worker.Start(_deviceManager, out wErr))
                {
                    startedWorkers.Add(worker);
                }
                else
                {
                    worker.Faulted -= OnWorkerFaulted;
                    worker.Dispose();
                    workerErrors.Add(wErr);
                    dev.StatusText = "Failed";
                }
            }

            if (startedWorkers.Count == 0 && _mirrorSourceDevice == null)
            {
                _isRunning = false;
                Interlocked.Exchange(ref abortCapture, 1);
                workersReady.Set();
                _captureThread.Join(1000);
                _captureThread = null;
                workersReady.Dispose();
                errorMessage = workerErrors.Count > 0 ? string.Join(" | ", workerErrors) : "Unable to start any selected output device.";
                return false;
            }

            // If user picked only Default + failed non-default device(s), clean up and report error
            if (startedWorkers.Count == 0 && workerErrors.Count > 0)
            {
                ClearMirrorSourceState();
                _isRunning = false;
                Interlocked.Exchange(ref abortCapture, 1);
                workersReady.Set();
                _captureThread.Join(1000);
                _captureThread = null;
                workersReady.Dispose();
                errorMessage = "Secondary output(s) failed: " + string.Join(" | ", workerErrors);
                return false;
            }

            lock (_workersLock)
            {
                _workers.Clear();
                _workers.AddRange(startedWorkers);
            }

            workersReady.Set();

            int activeTotal = startedWorkers.Count + (_mirrorSourceDevice != null ? 1 : 0);
            string msg = string.Format("Sharing active on {0} device{1}", activeTotal, activeTotal == 1 ? "" : "s");
            if (workerErrors.Count > 0)
            {
                msg += " (Partial: " + string.Join("; ", workerErrors) + ")";
                RaiseError(msg);
            }
            RaiseStatus(msg);
            return true;
        }

        public void Pause()
        {
            if (!_isRunning || _isPaused) return;
            _isPaused = true;
            RaiseStatus("Paused");
        }

        public void Resume()
        {
            if (!_isRunning || !_isPaused) return;
            _isPaused = false;
            RaiseStatus("Sharing active");
        }

        public void NotifyDeviceVolumeChanged(AudioDeviceInfo device)
        {
            // Workers read live software volume/mute directly in RenderLoop without touching Windows' endpoint volume bar.
        }

        public void SyncDeviceReferences(IEnumerable<AudioDeviceInfo> currentDevices)
        {
            if (currentDevices == null) return;
            var byId = new Dictionary<string, AudioDeviceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in currentDevices)
            {
                if (d != null && !string.IsNullOrEmpty(d.Id))
                {
                    byId[d.Id] = d;
                }
            }

            if (_mirrorSourceDevice != null)
            {
                AudioDeviceInfo updatedMirror;
                if (byId.TryGetValue(_mirrorSourceDevice.Id, out updatedMirror))
                {
                    _mirrorSourceDevice = updatedMirror;
                }
            }

            lock (_workersLock)
            {
                foreach (var w in _workers)
                {
                    AudioDeviceInfo updated;
                    if (byId.TryGetValue(w.Device.Id, out updated))
                    {
                        w.UpdateDeviceReference(updated);
                    }
                }
            }
        }

        public void Stop()
        {
            bool wasRunning = _isRunning;
            _isRunning = false;
            _isPaused = false;

            if (_captureThread != null && _captureThread.IsAlive)
            {
                _captureThread.Join(1500);
            }
            _captureThread = null;

            List<OutputStreamWorker> toDispose;
            lock (_workersLock)
            {
                toDispose = new List<OutputStreamWorker>(_workers);
                _workers.Clear();
            }

            foreach (var w in toDispose)
            {
                w.Faulted -= OnWorkerFaulted;
                w.Dispose();
            }

            ClearMirrorSourceState();

            if (wasRunning)
            {
                RaiseStatus("Stopped");
                var stopped = SessionStopped;
                if (stopped != null) stopped();
            }
        }

        private void ClearMirrorSourceState()
        {
            if (_mirrorSourceDevice != null)
            {
                _mirrorSourceDevice.IsMirrorSource = false;
                _mirrorSourceDevice.IsActiveInSession = false;
                _mirrorSourceDevice.StatusText = _mirrorSourceDevice.IsAvailable ? "Ready" : "Disconnected";
                _mirrorSourceDevice = null;
            }
        }

        private void OnWorkerFaulted(OutputStreamWorker worker, string reason)
        {
            int remaining;
            lock (_workersLock)
            {
                _workers.Remove(worker);
                remaining = _workers.Count + (_mirrorSourceDevice != null ? 1 : 0);
            }

            worker.Faulted -= OnWorkerFaulted;
            try { worker.Dispose(); } catch { }

            string notice = string.Format("{0} disconnected ({1}).", worker.Device.Name, reason);
            if (remaining > 0)
            {
                RaiseError(notice + " Continuing playback on remaining devices.");
            }
            else
            {
                RaiseError(notice + " No active outputs remain.");
                ThreadPool.QueueUserWorkItem(_ => Stop());
            }
        }

        private bool TryCreateCaptureClient(
            string defaultDeviceId,
            out IAudioClient audioClient,
            out IAudioCaptureClient captureClient,
            out AudioStreamFormat captureFmt,
            out bool usedProcessLoopback,
            out string errorMessage)
        {
            audioClient = null;
            captureClient = null;
            captureFmt = default(AudioStreamFormat);
            usedProcessLoopback = false;
            errorMessage = string.Empty;

            // 1. Try Windows Process Loopback (excludes current PID so self-playback never loops)
            if (TryActivateProcessLoopback(out audioClient, out captureFmt))
            {
                object capObj;
                Guid iidCap = AudioConstants.IID_IAudioCaptureClient;
                if (audioClient.GetService(ref iidCap, out capObj) == 0 && capObj != null)
                {
                    captureClient = (IAudioCaptureClient)capObj;
                    usedProcessLoopback = true;
                    return true;
                }
                Marshal.ReleaseComObject(audioClient);
                audioClient = null;
            }

            // 2. Fallback: Standard Endpoint Loopback on current Default Playback Device
            IMMDevice defDev = _deviceManager.GetDeviceById(defaultDeviceId);
            if (defDev == null)
            {
                errorMessage = "No active Windows default playback device found to capture audio from.";
                return false;
            }

            IntPtr mixFmtPtr = IntPtr.Zero;
            try
            {
                object acObj;
                Guid iidAc = AudioConstants.IID_IAudioClient;
                int hr = defDev.Activate(ref iidAc, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out acObj);
                if (hr != 0 || acObj == null)
                {
                    errorMessage = string.Format("Cannot open default device for capture (0x{0:X8}).", hr);
                    return false;
                }
                audioClient = (IAudioClient)acObj;

                hr = audioClient.GetMixFormat(out mixFmtPtr);
                if (hr != 0 || mixFmtPtr == IntPtr.Zero)
                {
                    errorMessage = "Failed to query capture audio format.";
                    return false;
                }

                captureFmt = AudioStreamFormat.FromWaveFormatPtr(mixFmtPtr);
                hr = audioClient.Initialize(
                    AudioConstants.AUDCLNT_SHAREMODE_SHARED,
                    AudioConstants.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    100000, // 10ms
                    0,
                    mixFmtPtr,
                    IntPtr.Zero);

                if (hr != 0)
                {
                    errorMessage = string.Format("Loopback capture Initialize failed (0x{0:X8}).", hr);
                    Marshal.ReleaseComObject(audioClient);
                    audioClient = null;
                    return false;
                }

                object capObj;
                Guid iidCap = AudioConstants.IID_IAudioCaptureClient;
                hr = audioClient.GetService(ref iidCap, out capObj);
                if (hr != 0 || capObj == null)
                {
                    errorMessage = "IAudioCaptureClient service unavailable.";
                    Marshal.ReleaseComObject(audioClient);
                    audioClient = null;
                    return false;
                }
                captureClient = (IAudioCaptureClient)capObj;
                return true;
            }
            finally
            {
                if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
                Marshal.ReleaseComObject(defDev);
            }
        }

        private static bool TryActivateProcessLoopback(out IAudioClient audioClient, out AudioStreamFormat format)
        {
            audioClient = null;
            format = default(AudioStreamFormat);

            IntPtr pAct = IntPtr.Zero;
            IntPtr pPv = IntPtr.Zero;
            IntPtr pWf = IntPtr.Zero;

            try
            {
                var actParams = new AUDIOCLIENT_ACTIVATION_PARAMS
                {
                    ActivationType = AudioConstants.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
                    ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
                    {
                        TargetProcessId = NativeMethods.GetCurrentProcessId(),
                        ProcessLoopbackMode = AudioConstants.PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE
                    }
                };

                pAct = Marshal.AllocHGlobal(Marshal.SizeOf(actParams));
                Marshal.StructureToPtr(actParams, pAct, false);

                var pv = new PROPVARIANT_BLOB
                {
                    vt = 65, // VT_BLOB
                    cbSize = (uint)Marshal.SizeOf(actParams),
                    pBlobData = pAct
                };
                pPv = Marshal.AllocHGlobal(Marshal.SizeOf(pv));
                Marshal.StructureToPtr(pv, pPv, false);

                var handler = new ProcessLoopbackCompletionHandler();
                Guid iidAc = AudioConstants.IID_IAudioClient;
                IActivateAudioInterfaceAsyncOperation op;
                int hr = NativeMethods.ActivateAudioInterfaceAsync(
                    AudioConstants.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
                    ref iidAc,
                    pPv,
                    handler,
                    out op);

                if (hr != 0 || !handler.Completed.Wait(3000) || handler.ActivationHr != 0 || handler.ActivatedObject == null)
                {
                    return false;
                }

                var ac = (IAudioClient)handler.ActivatedObject;
                var wf = new WAVEFORMATEX
                {
                    wFormatTag = 3, // IEEE_FLOAT
                    nChannels = 2,
                    nSamplesPerSec = 48000,
                    wBitsPerSample = 32,
                    nBlockAlign = 8,
                    nAvgBytesPerSec = 48000 * 8,
                    cbSize = 0
                };
                pWf = Marshal.AllocHGlobal(Marshal.SizeOf(wf));
                Marshal.StructureToPtr(wf, pWf, false);

                int hrInit = ac.Initialize(
                    AudioConstants.AUDCLNT_SHAREMODE_SHARED,
                    AudioConstants.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    100000, // 10ms
                    0,
                    pWf,
                    IntPtr.Zero);

                if (hrInit != 0)
                {
                    Marshal.ReleaseComObject(ac);
                    return false;
                }

                audioClient = ac;
                format = new AudioStreamFormat
                {
                    SampleRate = 48000,
                    Channels = 2,
                    BitsPerSample = 32,
                    BlockAlign = 8,
                    Kind = SampleFormatKind.Float32
                };
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pWf != IntPtr.Zero) Marshal.FreeHGlobal(pWf);
                if (pPv != IntPtr.Zero) Marshal.FreeHGlobal(pPv);
                if (pAct != IntPtr.Zero) Marshal.FreeHGlobal(pAct);
            }
        }

        private void CaptureLoop(IAudioClient captureClient, IAudioCaptureClient captureService, AudioStreamFormat captureFmt)
        {
            float[] stereoScratch = new float[4096 * 2];

            try
            {
                while (_isRunning)
                {
                    uint packetFrames;
                    int hr = captureService.GetNextPacketSize(out packetFrames);
                    if (hr != 0)
                    {
                        if (hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                        {
                            RaiseError("Capture audio source changed or disconnected.");
                        }
                        break;
                    }

                    if (packetFrames == 0)
                    {
                        Thread.Sleep(1);
                        continue;
                    }

                    while (_isRunning && packetFrames > 0)
                    {
                        IntPtr dataPtr;
                        uint framesToRead;
                        uint flags;
                        ulong devPos, qpcPos;

                        hr = captureService.GetBuffer(out dataPtr, out framesToRead, out flags, out devPos, out qpcPos);
                        if (hr != 0) break;

                        try
                        {
                            if (framesToRead > 0)
                            {
                                bool isSilent = (flags & AudioConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                                int neededSamples = (int)framesToRead * 2;
                                if (stereoScratch.Length < neededSamples)
                                {
                                    stereoScratch = new float[neededSamples];
                                }

                                if (isSilent)
                                {
                                    Array.Clear(stereoScratch, 0, neededSamples);
                                }
                                else
                                {
                                    AudioConverter.DecodeToStereoFloat(dataPtr, (int)framesToRead, captureFmt, ref stereoScratch);
                                }

                                OutputStreamWorker[] snapshot;
                                lock (_workersLock)
                                {
                                    snapshot = _workers.ToArray();
                                }

                                for (int i = 0; i < snapshot.Length; i++)
                                {
                                    snapshot[i].PushStereoAudio(stereoScratch, (int)framesToRead);
                                }

                                Interlocked.Increment(ref _capturedPacketCount);
                            }
                        }
                        finally
                        {
                            captureService.ReleaseBuffer(framesToRead);
                        }

                        if (captureService.GetNextPacketSize(out packetFrames) != 0)
                        {
                            packetFrames = 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_isRunning)
                {
                    RaiseError("Capture loop interrupted: " + ex.Message);
                }
            }
            finally
            {
                ReleaseCaptureObjects(captureClient, captureService);
                if (_isRunning)
                {
                    ThreadPool.QueueUserWorkItem(_ => Stop());
                }
            }
        }

        private static void ReleaseCaptureObjects(IAudioClient ac, IAudioCaptureClient cap)
        {
            if (ac != null)
            {
                try { ac.Stop(); } catch { }
            }
            if (cap != null)
            {
                try { Marshal.ReleaseComObject(cap); } catch { }
            }
            if (ac != null)
            {
                try { Marshal.ReleaseComObject(ac); } catch { }
            }
        }

        private void RaiseStatus(string msg)
        {
            var h = StatusChanged;
            if (h != null) h(msg);
        }

        private void RaiseError(string msg)
        {
            var h = ErrorOccurred;
            if (h != null) h(msg);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
