using System;
using System.Runtime.InteropServices;
using UniversalAudioShare.Interop;

namespace UniversalAudioShare.Engine
{
    internal enum SampleFormatKind
    {
        Float32,
        Pcm16,
        Pcm24,
        Pcm32
    }

    internal struct AudioStreamFormat
    {
        public int SampleRate;
        public int Channels;
        public int BitsPerSample;
        public int BlockAlign;
        public SampleFormatKind Kind;

        public static AudioStreamFormat FromWaveFormatPtr(IntPtr ptr)
        {
            var wf = Marshal.PtrToStructure<WAVEFORMATEX>(ptr);
            var fmt = new AudioStreamFormat
            {
                SampleRate = (int)wf.nSamplesPerSec,
                Channels = wf.nChannels,
                BitsPerSample = wf.wBitsPerSample,
                BlockAlign = wf.nBlockAlign,
                Kind = SampleFormatKind.Pcm16
            };

            if (wf.wFormatTag == 3)
            {
                fmt.Kind = SampleFormatKind.Float32;
            }
            else if (wf.wFormatTag == 1)
            {
                if (wf.wBitsPerSample == 16) fmt.Kind = SampleFormatKind.Pcm16;
                else if (wf.wBitsPerSample == 24) fmt.Kind = SampleFormatKind.Pcm24;
                else if (wf.wBitsPerSample == 32) fmt.Kind = SampleFormatKind.Pcm32;
            }
            else if (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22)
            {
                var wfx = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(ptr);
                if (wfx.SubFormat == AudioConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)
                {
                    fmt.Kind = SampleFormatKind.Float32;
                }
                else
                {
                    if (wf.wBitsPerSample == 16) fmt.Kind = SampleFormatKind.Pcm16;
                    else if (wf.wBitsPerSample == 24) fmt.Kind = SampleFormatKind.Pcm24;
                    else if (wf.wBitsPerSample == 32) fmt.Kind = SampleFormatKind.Pcm32;
                }
            }

            return fmt;
        }
    }

    /// <summary>
    /// Converts interleaved audio buffers between sample rates, channel counts, and PCM/Float32 representations.
    /// </summary>
    internal class AudioConverter
    {
        private readonly int _srcRate;
        private readonly int _srcChannels;
        private readonly int _dstRate;
        private readonly int _dstChannels;
        private float[] _stereoScratch = new float[0];
        private float[] _prevSample = new float[2];
        private bool _hasPrev;

        public AudioConverter(int srcRate, int srcChannels, int dstRate, int dstChannels)
        {
            _srcRate = Math.Max(8000, srcRate);
            _srcChannels = Math.Max(1, srcChannels);
            _dstRate = Math.Max(8000, dstRate);
            _dstChannels = Math.Max(1, dstChannels);
        }

        /// <summary>
        /// Decodes raw WASAPI capture buffer into normalized interleaved stereo float32 frames.
        /// </summary>
        public static void DecodeToStereoFloat(IntPtr srcPtr, int frames, AudioStreamFormat srcFmt, ref float[] stereoOut)
        {
            int needed = frames * 2;
            if (stereoOut == null || stereoOut.Length < needed)
            {
                stereoOut = new float[needed];
            }

            int ch = Math.Max(1, srcFmt.Channels);
            int totalSamples = frames * ch;

            if (srcFmt.Kind == SampleFormatKind.Float32)
            {
                float[] raw = new float[totalSamples];
                Marshal.Copy(srcPtr, raw, 0, totalSamples);
                for (int i = 0; i < frames; i++)
                {
                    int b = i * ch;
                    float left = raw[b];
                    float right = ch > 1 ? raw[b + 1] : left;
                    stereoOut[i * 2] = left;
                    stereoOut[i * 2 + 1] = right;
                }
            }
            else if (srcFmt.Kind == SampleFormatKind.Pcm16)
            {
                short[] raw = new short[totalSamples];
                Marshal.Copy(srcPtr, raw, 0, totalSamples);
                const float inv = 1.0f / 32768.0f;
                for (int i = 0; i < frames; i++)
                {
                    int b = i * ch;
                    float left = raw[b] * inv;
                    float right = ch > 1 ? raw[b + 1] * inv : left;
                    stereoOut[i * 2] = left;
                    stereoOut[i * 2 + 1] = right;
                }
            }
            else if (srcFmt.Kind == SampleFormatKind.Pcm32)
            {
                int[] raw = new int[totalSamples];
                Marshal.Copy(srcPtr, raw, 0, totalSamples);
                const float inv = 1.0f / 2147483648.0f;
                for (int i = 0; i < frames; i++)
                {
                    int b = i * ch;
                    float left = raw[b] * inv;
                    float right = ch > 1 ? raw[b + 1] * inv : left;
                    stereoOut[i * 2] = left;
                    stereoOut[i * 2 + 1] = right;
                }
            }
            else
            {
                // Pcm24 (3 bytes per sample)
                byte[] raw = new byte[frames * srcFmt.BlockAlign];
                Marshal.Copy(srcPtr, raw, 0, raw.Length);
                const float inv = 1.0f / 8388608.0f;
                for (int i = 0; i < frames; i++)
                {
                    int frameByte = i * srcFmt.BlockAlign;
                    float left = ReadInt24(raw, frameByte) * inv;
                    float right = ch > 1 ? ReadInt24(raw, frameByte + 3) * inv : left;
                    stereoOut[i * 2] = left;
                    stereoOut[i * 2 + 1] = right;
                }
            }
        }

        private static int ReadInt24(byte[] data, int offset)
        {
            int val = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);
            if ((val & 0x800000) != 0) val |= unchecked((int)0xFF000000);
            return val;
        }

        /// <summary>
        /// Resamples stereo float32 input frames into destination sample rate (still stereo float32 for ring buffer).
        /// </summary>
        public int ResampleStereo(float[] inputStereo, int inputFrames, ref float[] outputStereo)
        {
            if (inputFrames <= 0) return 0;

            if (_srcRate == _dstRate)
            {
                int count = inputFrames * 2;
                if (outputStereo == null || outputStereo.Length < count) outputStereo = new float[count];
                Array.Copy(inputStereo, 0, outputStereo, 0, count);
                _prevSample[0] = inputStereo[(inputFrames - 1) * 2];
                _prevSample[1] = inputStereo[(inputFrames - 1) * 2 + 1];
                _hasPrev = true;
                return inputFrames;
            }

            double ratio = (double)_srcRate / _dstRate;
            int outFrames = Math.Max(1, (int)Math.Round(inputFrames / ratio));
            int outSamples = outFrames * 2;
            if (outputStereo == null || outputStereo.Length < outSamples)
            {
                outputStereo = new float[outSamples];
            }

            if (_stereoScratch.Length < (inputFrames + 1) * 2)
            {
                _stereoScratch = new float[(inputFrames + 1) * 2];
            }

            if (_hasPrev)
            {
                _stereoScratch[0] = _prevSample[0];
                _stereoScratch[1] = _prevSample[1];
                Array.Copy(inputStereo, 0, _stereoScratch, 2, inputFrames * 2);
            }
            else
            {
                _stereoScratch[0] = inputStereo[0];
                _stereoScratch[1] = inputStereo[1];
                Array.Copy(inputStereo, 0, _stereoScratch, 2, inputFrames * 2);
            }

            for (int i = 0; i < outFrames; i++)
            {
                double srcPos = i * ratio;
                int idx = (int)srcPos;
                float frac = (float)(srcPos - idx);
                if (idx >= inputFrames)
                {
                    idx = inputFrames - 1;
                    frac = 1.0f;
                }

                int s0 = idx * 2;
                int s1 = (idx + 1) * 2;

                float l0 = _stereoScratch[s0];
                float l1 = _stereoScratch[s1];
                float r0 = _stereoScratch[s0 + 1];
                float r1 = _stereoScratch[s1 + 1];

                outputStereo[i * 2] = l0 + (l1 - l0) * frac;
                outputStereo[i * 2 + 1] = r0 + (r1 - r0) * frac;
            }

            _prevSample[0] = inputStereo[(inputFrames - 1) * 2];
            _prevSample[1] = inputStereo[(inputFrames - 1) * 2 + 1];
            _hasPrev = true;

            return outFrames;
        }

        /// <summary>
        /// Writes stereo float32 frames (with gain applied) into the target WASAPI render buffer format.
        /// </summary>
        public static void EncodeFromStereoFloat(float[] stereoSrc, int frames, float gain, AudioStreamFormat dstFmt, IntPtr dstPtr, ref byte[] byteScratch, ref float[] floatScratch, ref short[] shortScratch, ref int[] intScratch)
        {
            int dstCh = Math.Max(1, dstFmt.Channels);
            int totalSamples = frames * dstCh;

            if (dstFmt.Kind == SampleFormatKind.Float32)
            {
                if (floatScratch == null || floatScratch.Length < totalSamples) floatScratch = new float[totalSamples];
                for (int i = 0; i < frames; i++)
                {
                    float l = Clamp(stereoSrc[i * 2] * gain);
                    float r = Clamp(stereoSrc[i * 2 + 1] * gain);
                    int b = i * dstCh;
                    if (dstCh == 1)
                    {
                        floatScratch[b] = 0.5f * (l + r);
                    }
                    else
                    {
                        floatScratch[b] = l;
                        floatScratch[b + 1] = r;
                        for (int c = 2; c < dstCh; c++) floatScratch[b + c] = 0f;
                    }
                }
                Marshal.Copy(floatScratch, 0, dstPtr, totalSamples);
            }
            else if (dstFmt.Kind == SampleFormatKind.Pcm16)
            {
                if (shortScratch == null || shortScratch.Length < totalSamples) shortScratch = new short[totalSamples];
                for (int i = 0; i < frames; i++)
                {
                    float l = Clamp(stereoSrc[i * 2] * gain);
                    float r = Clamp(stereoSrc[i * 2 + 1] * gain);
                    int b = i * dstCh;
                    if (dstCh == 1)
                    {
                        shortScratch[b] = (short)(0.5f * (l + r) * 32767.0f);
                    }
                    else
                    {
                        shortScratch[b] = (short)(l * 32767.0f);
                        shortScratch[b + 1] = (short)(r * 32767.0f);
                        for (int c = 2; c < dstCh; c++) shortScratch[b + c] = 0;
                    }
                }
                Marshal.Copy(shortScratch, 0, dstPtr, totalSamples);
            }
            else if (dstFmt.Kind == SampleFormatKind.Pcm32)
            {
                if (intScratch == null || intScratch.Length < totalSamples) intScratch = new int[totalSamples];
                for (int i = 0; i < frames; i++)
                {
                    float l = Clamp(stereoSrc[i * 2] * gain);
                    float r = Clamp(stereoSrc[i * 2 + 1] * gain);
                    int b = i * dstCh;
                    if (dstCh == 1)
                    {
                        intScratch[b] = (int)(0.5f * (l + r) * 2147483647.0);
                    }
                    else
                    {
                        intScratch[b] = (int)(l * 2147483647.0);
                        intScratch[b + 1] = (int)(r * 2147483647.0);
                        for (int c = 2; c < dstCh; c++) intScratch[b + c] = 0;
                    }
                }
                Marshal.Copy(intScratch, 0, dstPtr, totalSamples);
            }
            else
            {
                int bytes = frames * dstFmt.BlockAlign;
                if (byteScratch == null || byteScratch.Length < bytes) byteScratch = new byte[bytes];
                Array.Clear(byteScratch, 0, bytes);
                for (int i = 0; i < frames; i++)
                {
                    float l = Clamp(stereoSrc[i * 2] * gain);
                    float r = Clamp(stereoSrc[i * 2 + 1] * gain);
                    int b = i * dstFmt.BlockAlign;
                    if (dstCh == 1)
                    {
                        WriteInt24(byteScratch, b, (int)(0.5f * (l + r) * 8388607.0f));
                    }
                    else
                    {
                        WriteInt24(byteScratch, b, (int)(l * 8388607.0f));
                        WriteInt24(byteScratch, b + 3, (int)(r * 8388607.0f));
                    }
                }
                Marshal.Copy(byteScratch, 0, dstPtr, bytes);
            }
        }

        private static void WriteInt24(byte[] buf, int offset, int val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
        }

        private static float Clamp(float v)
        {
            if (v > 0.94f || v < -0.94f) return BassBoostFilter.SoftLimit(v);
            return v;
        }
    }
}
