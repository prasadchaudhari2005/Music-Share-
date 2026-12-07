using System;
using System.Runtime.InteropServices;
using System.Threading;
using UniversalAudioShare.Interop;
using UniversalAudioShare.Models;

namespace UniversalAudioShare.Engine
{
    /// <summary>
    /// Independent WASAPI shared-mode render worker for a single output endpoint.
    /// Owns its own ring buffer, sample-rate converter, gain control, delay buffer, and recovery handling.
    /// </summary>
    internal class OutputStreamWorker : IDisposable
    {
        private volatile AudioDeviceInfo _device;
        private readonly int _captureSampleRate;
        private readonly Func<float> _getMasterVolume;
        private readonly Func<bool> _getIsPaused;

        private Thread _thread;
        private volatile bool _stopRequested;
        private volatile bool _isFaulted;

        private AudioStreamFormat _deviceFormat;
        private AudioConverter _converter;
        private BassBoostFilter _bassFilter;
        private FloatRingBuffer _ringBuffer;
        private float[] _resampleScratch = new float[0];

        private double _baseBufferMs = 30.0;
        private int _lastConfiguredDelayMs;
        private float _currentGain;
        private long _totalFramesRendered;

        public AudioDeviceInfo Device { get { return _device; } }
        public bool IsFaulted { get { return _isFaulted; } }
        public long TotalFramesRendered { get { return Interlocked.Read(ref _totalFramesRendered); } }
        public long UnderrunCount { get { return _ringBuffer != null ? _ringBuffer.UnderrunCount : 0; } }

        public event Action<OutputStreamWorker, string> Faulted;

        public OutputStreamWorker(
            AudioDeviceInfo device,
            int captureSampleRate,
            Func<float> getMasterVolume,
            Func<bool> getIsPaused)
        {
            _device = device;
            _captureSampleRate = captureSampleRate;
            _getMasterVolume = getMasterVolume;
            _getIsPaused = getIsPaused;
            _lastConfiguredDelayMs = device.DelayMs;
        }

        public void UpdateDeviceReference(AudioDeviceInfo device)
        {
            if (device != null && string.Equals(device.Id, _device.Id, StringComparison.OrdinalIgnoreCase))
            {
                _device = device;
            }
        }

        public bool Start(AudioDeviceManager deviceManager, out string errorMessage)
        {
            errorMessage = string.Empty;
            var dev = _device;
            IMMDevice mmDevice = deviceManager.GetDeviceById(dev.Id);
            if (mmDevice == null)
            {
                errorMessage = "Device not found: " + dev.Name;
                return false;
            }

            _currentGain = (_getIsPaused() || dev.IsMuted) ? 0f : (_getMasterVolume() * dev.Volume);

            IAudioClient audioClient = null;
            IAudioRenderClient renderClient = null;
            IntPtr mixFmtPtr = IntPtr.Zero;
            AutoResetEvent audioEvent = null;

            try
            {
                object acObj;
                Guid iidAc = AudioConstants.IID_IAudioClient;
                int hr = mmDevice.Activate(ref iidAc, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out acObj);
                if (hr != 0 || acObj == null)
                {
                    errorMessage = string.Format("Failed to activate {0} (0x{1:X8})", _device.Name, hr);
                    return false;
                }
                audioClient = (IAudioClient)acObj;

                hr = audioClient.GetMixFormat(out mixFmtPtr);
                if (hr != 0 || mixFmtPtr == IntPtr.Zero)
                {
                    errorMessage = string.Format("Failed to read mix format for {0} (0x{1:X8})", _device.Name, hr);
                    return false;
                }

                _deviceFormat = AudioStreamFormat.FromWaveFormatPtr(mixFmtPtr);
                long defPeriod, minPeriod;
                audioClient.GetDevicePeriod(out defPeriod, out minPeriod);
                double periodMs = defPeriod > 0 ? defPeriod / 10000.0 : 10.0;
                _baseBufferMs = 0.0;

                // Initialize minimum-latency shared-mode WASAPI endpoint buffer (event-driven)
                long bufferDuration100Ns = 0;
                hr = audioClient.Initialize(
                    AudioConstants.AUDCLNT_SHAREMODE_SHARED,
                    AudioConstants.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                    bufferDuration100Ns,
                    0,
                    mixFmtPtr,
                    IntPtr.Zero);

                bool useEventCallback = (hr == 0);
                if (!useEventCallback)
                {
                    // Fallback to timer-driven shared mode if driver rejects event callback
                    hr = audioClient.Initialize(
                        AudioConstants.AUDCLNT_SHAREMODE_SHARED,
                        0,
                        bufferDuration100Ns,
                        0,
                        mixFmtPtr,
                        IntPtr.Zero);
                    if (hr != 0)
                    {
                        errorMessage = string.Format("WASAPI Initialize failed for {0} (0x{1:X8})", _device.Name, hr);
                        return false;
                    }
                }

                uint bufferFrames;
                audioClient.GetBufferSize(out bufferFrames);

                long streamLatency100Ns = 0;
                audioClient.GetStreamLatency(out streamLatency100Ns);
                double osLatencyMs = streamLatency100Ns > 0 ? (streamLatency100Ns / 10000.0) : periodMs;
                double btEstimate = _device.TransportType == AudioTransportType.Bluetooth ? 130.0 : 0.0;
                _device.EstimatedLatencyMs = osLatencyMs + _baseBufferMs + btEstimate;

                if (useEventCallback)
                {
                    audioEvent = new AutoResetEvent(false);
                    hr = audioClient.SetEventHandle(audioEvent.SafeWaitHandle.DangerousGetHandle());
                    if (hr != 0)
                    {
                        useEventCallback = false;
                        audioEvent.Dispose();
                        audioEvent = null;
                    }
                }

                object renObj;
                Guid iidRen = AudioConstants.IID_IAudioRenderClient;
                hr = audioClient.GetService(ref iidRen, out renObj);
                if (hr != 0 || renObj == null)
                {
                    errorMessage = string.Format("IAudioRenderClient unavailable for {0} (0x{1:X8})", _device.Name, hr);
                    return false;
                }
                renderClient = (IAudioRenderClient)renObj;

                _converter = new AudioConverter(_captureSampleRate, 2, _deviceFormat.SampleRate, _deviceFormat.Channels);
                _bassFilter = new BassBoostFilter(_deviceFormat.SampleRate);
                int ringCapacityFrames = (int)(_deviceFormat.SampleRate * 1.5); // 1.5s max capacity
                _ringBuffer = new FloatRingBuffer(ringCapacityFrames, 2);
                int prefillFrames = MsToFrames(_device.DelayMs);
                _ringBuffer.PrefillSilence(prefillFrames);

                // Pre-fill 1 engine period with silence before Start() for lowest startup latency
                uint initialSilenceFrames = Math.Min(bufferFrames, (uint)Math.Max(1, MsToFrames(periodMs)));
                IntPtr initData;
                if (renderClient.GetBuffer(initialSilenceFrames, out initData) == 0)
                {
                    renderClient.ReleaseBuffer(initialSilenceFrames, AudioConstants.AUDCLNT_BUFFERFLAGS_SILENT);
                }

                hr = audioClient.Start();
                if (hr != 0)
                {
                    errorMessage = string.Format("Failed to start playback on {0} (0x{1:X8})", _device.Name, hr);
                    return false;
                }

                _device.IsActiveInSession = true;
                _device.StatusText = "Streaming";

                var started = new ManualResetEventSlim(false);
                var acRef = audioClient;
                var rcRef = renderClient;
                var devRef = mmDevice;
                var evRef = audioEvent;
                var fmtPtrRef = mixFmtPtr;

                // Ownership transferred to worker thread
                audioClient = null;
                renderClient = null;
                mmDevice = null;
                audioEvent = null;
                mixFmtPtr = IntPtr.Zero;

                _thread = new Thread(() =>
                {
                    started.Set();
                    RenderLoop(devRef, acRef, rcRef, evRef, fmtPtrRef, bufferFrames, useEventCallback);
                });
                _thread.IsBackground = true;
                _thread.Priority = ThreadPriority.AboveNormal;
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Name = "AudioOut_" + _device.Name;
                _thread.Start();
                started.Wait(1000);
                started.Dispose();

                return true;
            }
            finally
            {
                if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
                if (audioEvent != null) audioEvent.Dispose();
                if (renderClient != null) Marshal.ReleaseComObject(renderClient);
                if (audioClient != null) Marshal.ReleaseComObject(audioClient);
                if (mmDevice != null) Marshal.ReleaseComObject(mmDevice);
            }
        }

        public void PushStereoAudio(float[] stereoCaptureFrames, int captureFrameCount)
        {
            if (_stopRequested || _isFaulted || _ringBuffer == null || _converter == null) return;
            if (captureFrameCount <= 0) return;

            var dev = _device;
            int desiredDelayMs = dev.DelayMs;
            if (desiredDelayMs > _lastConfiguredDelayMs)
            {
                int extraFrames = MsToFrames(desiredDelayMs - _lastConfiguredDelayMs);
                _ringBuffer.PrefillSilence(extraFrames);
            }
            _lastConfiguredDelayMs = desiredDelayMs;

            int resampledFrames = _converter.ResampleStereo(stereoCaptureFrames, captureFrameCount, ref _resampleScratch);
            int maxQueuedFrames = MsToFrames(desiredDelayMs + 10.0);
            _ringBuffer.Write(_resampleScratch, resampledFrames, maxQueuedFrames);
        }

        private int MsToFrames(double ms)
        {
            return Math.Max(0, (int)Math.Round(_deviceFormat.SampleRate * (ms / 1000.0)));
        }

        private void RenderLoop(
            IMMDevice mmDevice,
            IAudioClient audioClient,
            IAudioRenderClient renderClient,
            AutoResetEvent audioEvent,
            IntPtr mixFmtPtr,
            uint bufferFrames,
            bool useEventCallback)
        {
            float[] stereoReadBuf = new float[bufferFrames * 2];
            byte[] byteScratch = null;
            float[] floatScratch = null;
            short[] shortScratch = null;
            int[] intScratch = null;

            try
            {
                while (!_stopRequested)
                {
                    if (useEventCallback && audioEvent != null)
                    {
                        audioEvent.WaitOne(12);
                    }
                    else
                    {
                        Thread.Sleep(2);
                    }

                    if (_stopRequested) break;

                    uint paddingFrames;
                    int hr = audioClient.GetCurrentPadding(out paddingFrames);
                    if (hr != 0)
                    {
                        HandleRenderError(hr);
                        break;
                    }

                    if (paddingFrames >= bufferFrames) continue;
                    uint framesAvailable = bufferFrames - paddingFrames;
                    if (framesAvailable == 0) continue;

                    if (stereoReadBuf.Length < framesAvailable * 2)
                    {
                        stereoReadBuf = new float[framesAvailable * 2];
                    }

                    var dev = _device;
                    bool isPausedOrMuted = _getIsPaused() || dev.IsMuted;
                    float targetGain = isPausedOrMuted ? 0f : (_getMasterVolume() * dev.Volume);

                    // Read from ring buffer even while muted so timing stays aligned on unmute
                    _ringBuffer.Read(stereoReadBuf, (int)framesAvailable);

                    if (!isPausedOrMuted && _bassFilter != null && dev.BassBoost > 0.005f)
                    {
                        _bassFilter.ProcessInPlace(stereoReadBuf, (int)framesAvailable, dev.BassBoost);
                    }

                    IntPtr dstData;
                    hr = renderClient.GetBuffer(framesAvailable, out dstData);
                    if (hr != 0)
                    {
                        HandleRenderError(hr);
                        break;
                    }

                    if (isPausedOrMuted && _currentGain < 0.001f)
                    {
                        _currentGain = 0f;
                        hr = renderClient.ReleaseBuffer(framesAvailable, AudioConstants.AUDCLNT_BUFFERFLAGS_SILENT);
                    }
                    else
                    {
                        // Smooth gain step to prevent clicks
                        _currentGain = _currentGain + (targetGain - _currentGain) * 0.35f;
                        AudioConverter.EncodeFromStereoFloat(
                            stereoReadBuf,
                            (int)framesAvailable,
                            _currentGain,
                            _deviceFormat,
                            dstData,
                            ref byteScratch,
                            ref floatScratch,
                            ref shortScratch,
                            ref intScratch);
                        hr = renderClient.ReleaseBuffer(framesAvailable, 0);
                    }

                    if (hr != 0)
                    {
                        HandleRenderError(hr);
                        break;
                    }

                    Interlocked.Add(ref _totalFramesRendered, framesAvailable);
                }
            }
            catch (Exception ex)
            {
                if (!_stopRequested)
                {
                    _isFaulted = true;
                    _device.IsActiveInSession = false;
                    _device.StatusText = "Disconnected";
                    var handler = Faulted;
                    if (handler != null) handler(this, ex.Message);
                }
            }
            finally
            {
                try { audioClient.Stop(); } catch { }
                if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
                if (audioEvent != null) audioEvent.Dispose();
                try { Marshal.ReleaseComObject(renderClient); } catch { }
                try { Marshal.ReleaseComObject(audioClient); } catch { }
                try { Marshal.ReleaseComObject(mmDevice); } catch { }
            }
        }

        private void HandleRenderError(int hr)
        {
            if (_stopRequested) return;
            _isFaulted = true;
            _device.IsActiveInSession = false;
            string reason = hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED
                ? "Device disconnected"
                : string.Format("Audio error (0x{0:X8})", hr);
            _device.StatusText = reason;
            var handler = Faulted;
            if (handler != null) handler(this, reason);
        }

        public void Dispose()
        {
            _stopRequested = true;
            if (_thread != null && _thread.IsAlive)
            {
                _thread.Join(1000);
            }
            var dev = _device;
            dev.IsActiveInSession = false;
            if (!_isFaulted)
            {
                dev.StatusText = dev.IsAvailable ? "Ready" : "Disconnected";
            }
        }
    }
}
