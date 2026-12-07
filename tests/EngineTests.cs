using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UniversalAudioShare.Engine;
using UniversalAudioShare.Interop;
using UniversalAudioShare.Models;

namespace UniversalAudioShare.Tests
{
    class Program
    {
        static int _passed;
        static int _failed;

        static void Assert(bool cond, string name, string detail = "")
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " -> " + detail));
            }
        }

        [MTAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--tone-child")
            {
                PlayQuietToneChild();
                return 0;
            }

            Console.WriteLine("=== UniversalAudioShare Engine Verification ===");
            TestRingBuffer();
            TestResamplerAndEncoding();
            TestBassBoostFilter();
            TestThreeDeviceFanOutAndMaxLimit();
            TestLiveWasapiMultiDeviceEngine();

            Console.WriteLine(string.Format("\nSummary: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        static void TestRingBuffer()
        {
            var rb = new FloatRingBuffer(1000, 2);
            rb.PrefillSilence(50);
            Assert(rb.BufferedFrames == 50, "RingBuffer prefill delay frames == 50");

            float[] input = new float[100 * 2];
            for (int i = 0; i < 100; i++)
            {
                input[i * 2] = i + 1;
                input[i * 2 + 1] = -(i + 1);
            }
            rb.Write(input, 100, 500);
            Assert(rb.BufferedFrames == 150, "RingBuffer buffered frames == 150");

            float[] outBuf = new float[150 * 2];
            int read = rb.Read(outBuf, 150);
            Assert(read == 150, "RingBuffer read 150 frames");
            Assert(Math.Abs(outBuf[0]) < 1e-6 && Math.Abs(outBuf[50 * 2] - 1.0f) < 1e-6 && Math.Abs(outBuf[149 * 2] - 100.0f) < 1e-6,
                "RingBuffer preserves silence delay followed by exact samples");

            // Test drift clamp
            rb.Clear();
            rb.Write(new float[400 * 2], 400, 120);
            Assert(rb.BufferedFrames == 120 && rb.OverrunTrimCount >= 1, "RingBuffer clamps clock drift to maxQueuedFrames");
        }

        static void TestResamplerAndEncoding()
        {
            var conv = new AudioConverter(48000, 2, 44100, 2);
            int inFrames = 480; // 10ms at 48kHz
            float[] inBuf = new float[inFrames * 2];
            for (int i = 0; i < inFrames; i++)
            {
                float s = (float)Math.Sin(2.0 * Math.PI * 1000.0 * i / 48000.0);
                inBuf[i * 2] = s;
                inBuf[i * 2 + 1] = -s;
            }

            float[] outBuf = null;
            int outFrames = conv.ResampleStereo(inBuf, inFrames, ref outBuf);
            Assert(outFrames == 441, "Resampler 48kHz->44.1kHz produces 441 frames per 10ms", "got " + outFrames);

            bool validRange = true;
            for (int i = 0; i < outFrames * 2; i++)
            {
                if (float.IsNaN(outBuf[i]) || Math.Abs(outBuf[i]) > 1.01f)
                {
                    validRange = false;
                    break;
                }
            }
            Assert(validRange, "Resampler output has no NaNs or clipping");

            Assert(Marshal.SizeOf(typeof(WAVEFORMATEX)) == 18 && Marshal.SizeOf(typeof(WAVEFORMATEXTENSIBLE)) == 40,
                "WAVEFORMATEX (18B) and WAVEFORMATEXTENSIBLE (40B) match native Windows packing");

            // Test Pcm16 mono encode
            var fmt16Mono = new AudioStreamFormat
            {
                SampleRate = 16000,
                Channels = 1,
                BitsPerSample = 16,
                BlockAlign = 2,
                Kind = SampleFormatKind.Pcm16
            };
            float[] stereoTest = new float[] { 0.5f, 0.5f, -0.5f, -0.5f };
            IntPtr dst = Marshal.AllocHGlobal(4);
            try
            {
                byte[] b = null; float[] f = null; short[] s16 = null; int[] i32 = null;
                AudioConverter.EncodeFromStereoFloat(stereoTest, 2, 1.0f, fmt16Mono, dst, ref b, ref f, ref s16, ref i32);
                short[] check = new short[2];
                Marshal.Copy(dst, check, 0, 2);
                Assert(Math.Abs(check[0] - 16383) <= 2 && Math.Abs(check[1] + 16383) <= 2,
                    "EncodeFromStereoFloat Pcm16 mono downmix accurate",
                    string.Format("got [{0}, {1}]", check[0], check[1]));
            }
            finally
            {
                Marshal.FreeHGlobal(dst);
            }
        }

        static void TestBassBoostFilter()
        {
            // 1. Bypass at level 0
            var bypass = new BassBoostFilter(48000);
            float[] orig = new float[] { 0.25f, -0.25f, 0.5f, -0.5f };
            float[] copy = (float[])orig.Clone();
            bypass.ProcessInPlace(copy, 2, 0f);
            Assert(Math.Abs(copy[0] - orig[0]) < 1e-6 && Math.Abs(copy[3] - orig[3]) < 1e-6,
                "BassBoost level 0% is transparent bypass");

            // 2. Boost 60Hz bass significantly relative to 4000Hz treble at 100% (+12 dB)
            var filter = new BassBoostFilter(48000);
            int frames = 4800; // 100ms
            float[] lowBuf = new float[frames * 2];
            float[] highBuf = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float lo = (float)(0.2 * Math.Sin(2.0 * Math.PI * 60.0 * i / 48000.0));
                float hi = (float)(0.2 * Math.Sin(2.0 * Math.PI * 4000.0 * i / 48000.0));
                lowBuf[i * 2] = lo; lowBuf[i * 2 + 1] = lo;
                highBuf[i * 2] = hi; highBuf[i * 2 + 1] = hi;
            }
            filter.ProcessInPlace(lowBuf, frames, 1.0f);
            filter.Reset();
            filter.ProcessInPlace(highBuf, frames, 1.0f);

            double rmsLow = 0, rmsHigh = 0;
            for (int i = frames / 2; i < frames; i++)
            {
                rmsLow += lowBuf[i * 2] * lowBuf[i * 2];
                rmsHigh += highBuf[i * 2] * highBuf[i * 2];
            }
            rmsLow = Math.Sqrt(rmsLow / (frames / 2));
            rmsHigh = Math.Sqrt(rmsHigh / (frames / 2));
            Assert(rmsLow > rmsHigh * 2.5, "BassBoost +12dB boosts 60Hz bass strongly over 4kHz treble",
                string.Format("rmsLow={0:F4}, rmsHigh={1:F4}", rmsLow, rmsHigh));

            // 3. Soft-limiter prevents hard digital clipping even on hot 0.95 amplitude 60Hz input
            filter.Reset();
            float[] hot = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float s = (float)(0.95 * Math.Sin(2.0 * Math.PI * 60.0 * i / 48000.0));
                hot[i * 2] = s; hot[i * 2 + 1] = s;
            }
            filter.ProcessInPlace(hot, frames, 1.0f);
            float maxAbs = 0;
            for (int i = 0; i < hot.Length; i++) maxAbs = Math.Max(maxAbs, Math.Abs(hot[i]));
            Assert(maxAbs <= 1.0001f, "BassBoost soft limiter keeps peak within [-1, +1]", "maxAbs=" + maxAbs.ToString("F4"));
        }

        static void TestThreeDeviceFanOutAndMaxLimit()
        {
            // Verify 3-device simultaneous conversion + buffering at mixed sample rates (44.1kHz BT, 48kHz Wired, 96kHz USB DAC)
            int[] rates = new int[] { 44100, 48000, 96000 };
            var converters = new AudioConverter[3];
            var buffers = new FloatRingBuffer[3];
            for (int i = 0; i < 3; i++)
            {
                converters[i] = new AudioConverter(48000, 2, rates[i], 2);
                buffers[i] = new FloatRingBuffer(rates[i], 2);
                buffers[i].PrefillSilence(rates[i] * 20 / 1000);
            }

            float[] src = new float[480 * 2];
            for (int f = 0; f < 480; f++)
            {
                src[f * 2] = 0.25f;
                src[f * 2 + 1] = -0.25f;
            }

            float[] tmp = null;
            for (int i = 0; i < 3; i++)
            {
                int n = converters[i].ResampleStereo(src, 480, ref tmp);
                buffers[i].Write(tmp, n, rates[i]);
            }

            Assert(buffers[0].BufferedFrames == (441 + 882) && buffers[1].BufferedFrames == (480 + 960) && buffers[2].BufferedFrames == (960 + 1920),
                "3-output fan-out converts 48kHz into 44.1kHz / 48kHz / 96kHz buffers accurately");

            using (var mgr = new AudioDeviceManager())
            using (var eng = new AudioSharingEngine(mgr))
            {
                var four = new List<AudioDeviceInfo>
                {
                    new AudioDeviceInfo { Id = "1", Name = "D1", ConnectionState = EndpointConnectionState.Active },
                    new AudioDeviceInfo { Id = "2", Name = "D2", ConnectionState = EndpointConnectionState.Active },
                    new AudioDeviceInfo { Id = "3", Name = "D3", ConnectionState = EndpointConnectionState.Active },
                    new AudioDeviceInfo { Id = "4", Name = "D4", ConnectionState = EndpointConnectionState.Active }
                };
                string err;
                bool ok = eng.Start(four, out err);
                Assert(!ok && err.Contains("3"), "Engine enforces maximum 3 simultaneous selected outputs");
            }
        }

        static void TestLiveWasapiMultiDeviceEngine()
        {
            using (var manager = new AudioDeviceManager())
            using (var engine = new AudioSharingEngine(manager))
            {
                var all = manager.EnumerateOutputDevices();
                var active = new List<AudioDeviceInfo>();
                foreach (var d in all)
                {
                    Console.WriteLine(string.Format("  Device: {0} | Type={1} | State={2} | Default={3} | {4}",
                        d.Name, d.TransportLabel, d.ConnectionBadge, d.IsDefault, d.FormatSummary));
                    if (d.IsAvailable && active.Count < AudioSharingEngine.MaxSelectedDevices)
                    {
                        active.Add(d);
                    }
                }

                Assert(active.Count >= 1, "Detected at least 1 active WASAPI output endpoint", "found " + active.Count);
                if (active.Count == 0) return;

                bool allStartAt20Pct = true;
                foreach (var d in active)
                {
                    if (Math.Abs(d.Volume - 0.20f) > 0.001f || d.VolumePercent != 20)
                    {
                        allStartAt20Pct = false;
                        break;
                    }
                }
                Assert(allStartAt20Pct, "Enumerated devices start at 20% default volume without reading Windows volume bar");

                // Start child tone process so ProcessLoopback captures real audio packets
                var psi = new ProcessStartInfo(typeof(Program).Assembly.Location, "--tone-child")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                var child = Process.Start(psi);
                Thread.Sleep(250);

                try
                {
                    // Start from an STA thread (simulating WPF UI thread) to verify ProcessLoopback never falls back
                    string err = "";
                    bool started = false;
                    var staDone = new ManualResetEventSlim(false);
                    var sta = new Thread(() =>
                    {
                        started = engine.Start(active, out err);
                        staDone.Set();
                    });
                    sta.SetApartmentState(ApartmentState.STA);
                    sta.Start();
                    staDone.Wait();
                    sta.Join();
                    staDone.Dispose();

                    Assert(started, "AudioSharingEngine.Start succeeded from STA thread across " + active.Count + " active endpoint(s)", err);
                    if (!started) return;

                    Assert(engine.UsingProcessLoopback, "ProcessLoopback mode active on Windows 11 from STA thread");

                    Thread.Sleep(600);
                    long packets1 = engine.CapturedPacketCount;
                    Assert(packets1 > 5, "Captured real WASAPI loopback packets", "packets=" + packets1);

                    // Test Pause & Resume
                    engine.Pause();
                    Assert(engine.IsPaused, "Engine paused cleanly");
                    Thread.Sleep(200);
                    engine.Resume();
                    Assert(!engine.IsPaused, "Engine resumed cleanly");

                    // Test live per-device Volume, BassBoost, Mute, and Delay adjustment
                    engine.MasterVolume = 0.8f;
                    for (int idx = 0; idx < active.Count; idx++)
                    {
                        var d = active[idx];
                        d.Volume = 0.7f;
                        d.DelayMs = 40;
                        d.BassBoost = (idx % 2 == 0) ? 0.0f : 0.80f;
                        engine.NotifyDeviceVolumeChanged(d);
                    }
                    Assert(active[0].BassBoostLabel == "Default" && (active.Count < 2 || active[1].BassBoostLabel == "+9.6 dB"),
                        "Per-device BassBoost labels format Default and +dB accurately");
                    Thread.Sleep(300);

                    long packets2 = engine.CapturedPacketCount;
                    long rendered = engine.GetTotalRenderedFrames();
                    Assert(packets2 > packets1, "Engine continued capturing after volume/delay/pause-resume",
                        string.Format("p1={0}, p2={1}", packets1, packets2));
                    Assert(active.Count < 2 || rendered > 1000, "Secondary WASAPI output worker(s) rendered real PCM frames",
                        "rendered=" + rendered);

                    engine.Stop();
                    Assert(!engine.IsRunning, "Engine stopped cleanly and restored state");
                }
                finally
                {
                    try
                    {
                        if (child != null && !child.HasExited)
                        {
                            child.WaitForExit(2000);
                        }
                    }
                    catch { }
                }
            }
        }

        static void PlayQuietToneChild()
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            IMMDevice dev;
            if (enumerator.GetDefaultAudioEndpoint(AudioConstants.eRender, AudioConstants.eMultimedia, out dev) != 0) return;
            object acObj;
            Guid iidAc = AudioConstants.IID_IAudioClient;
            if (dev.Activate(ref iidAc, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out acObj) != 0) return;
            var ac = (IAudioClient)acObj;
            IntPtr fmtPtr;
            ac.GetMixFormat(out fmtPtr);
            var fmt = AudioStreamFormat.FromWaveFormatPtr(fmtPtr);
            ac.Initialize(AudioConstants.AUDCLNT_SHAREMODE_SHARED, 0, 500000, 0, fmtPtr, IntPtr.Zero);
            uint bufFrames;
            ac.GetBufferSize(out bufFrames);
            object renObj;
            Guid iidRen = AudioConstants.IID_IAudioRenderClient;
            ac.GetService(ref iidRen, out renObj);
            var ren = (IAudioRenderClient)renObj;
            ac.Start();

            double phase = 0;
            double step = 2.0 * Math.PI * 440.0 / fmt.SampleRate;
            float[] stereo = new float[bufFrames * 2];
            byte[] b = null; float[] f = null; short[] s16 = null; int[] i32 = null;

            for (int t = 0; t < 180; t++)
            {
                uint pad;
                if (ac.GetCurrentPadding(out pad) != 0) break;
                uint avail = bufFrames - pad;
                if (avail > 0)
                {
                    if (stereo.Length < avail * 2) stereo = new float[avail * 2];
                    for (uint i = 0; i < avail; i++)
                    {
                        float s = (float)(0.004 * Math.Sin(phase));
                        phase += step;
                        stereo[i * 2] = s;
                        stereo[i * 2 + 1] = s;
                    }
                    IntPtr dst;
                    if (ren.GetBuffer(avail, out dst) == 0)
                    {
                        AudioConverter.EncodeFromStereoFloat(stereo, (int)avail, 1.0f, fmt, dst, ref b, ref f, ref s16, ref i32);
                        ren.ReleaseBuffer(avail, 0);
                    }
                }
                Thread.Sleep(10);
            }
            ac.Stop();
            Marshal.FreeCoTaskMem(fmtPtr);
        }
    }
}
