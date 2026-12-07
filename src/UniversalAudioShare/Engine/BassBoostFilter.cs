using System;

namespace UniversalAudioShare.Engine
{
    /// <summary>
    /// 2nd-order Butterworth low-shelf biquad bass booster (135 Hz, 0 to +12 dB) with high-knee soft limiting.
    /// Operates in-place on interleaved stereo float32 frames.
    /// </summary>
    internal class BassBoostFilter
    {
        private const double ShelfFrequencyHz = 135.0;
        private const double MaxGainDb = 12.0;

        private readonly int _sampleRate;
        private double _b0 = 1.0, _b1, _b2, _a1, _a2;
        private double _z1L, _z2L, _z1R, _z2R;
        private float _lastLevel = -1f;

        public BassBoostFilter(int sampleRate)
        {
            _sampleRate = Math.Max(8000, sampleRate);
            UpdateCoefficients(0f);
        }

        public void Reset()
        {
            _z1L = _z2L = _z1R = _z2R = 0.0;
        }

        public void ProcessInPlace(float[] stereoFrames, int frameCount, float level0To1)
        {
            if (stereoFrames == null || frameCount <= 0) return;
            float clamped = Math.Max(0f, Math.Min(1f, level0To1));
            if (clamped < 0.005f)
            {
                _lastLevel = 0f;
                return;
            }

            if (Math.Abs(clamped - _lastLevel) > 0.005f)
            {
                UpdateCoefficients(clamped);
            }

            double b0 = _b0, b1 = _b1, b2 = _b2, a1 = _a1, a2 = _a2;
            double z1L = _z1L, z2L = _z2L, z1R = _z1R, z2R = _z2R;

            for (int i = 0; i < frameCount; i++)
            {
                int idx = i * 2;
                double inL = stereoFrames[idx];
                double inR = stereoFrames[idx + 1];

                double outL = b0 * inL + z1L;
                z1L = b1 * inL - a1 * outL + z2L;
                z2L = b2 * inL - a2 * outL;

                double outR = b0 * inR + z1R;
                z1R = b1 * inR - a1 * outR + z2R;
                z2R = b2 * inR - a2 * outR;

                stereoFrames[idx] = SoftLimit(outL);
                stereoFrames[idx + 1] = SoftLimit(outR);
            }

            _z1L = z1L;
            _z2L = z2L;
            _z1R = z1R;
            _z2R = z2R;
        }

        private void UpdateCoefficients(float level0To1)
        {
            _lastLevel = level0To1;
            double gainDb = level0To1 * MaxGainDb;
            double a = Math.Pow(10.0, gainDb / 40.0);
            double w0 = 2.0 * Math.PI * ShelfFrequencyHz / _sampleRate;
            double cosW0 = Math.Cos(w0);
            double sinW0 = Math.Sin(w0);
            // Slope S = 1.0 (Butterworth low-shelf)
            double alpha = (sinW0 / 2.0) * Math.Sqrt((a + 1.0 / a) * (1.0 / 1.0 - 1.0) + 2.0);
            double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

            double a0 = (a + 1.0) + (a - 1.0) * cosW0 + twoSqrtAAlpha;
            _b0 = (a * ((a + 1.0) - (a - 1.0) * cosW0 + twoSqrtAAlpha)) / a0;
            _b1 = (2.0 * a * ((a - 1.0) - (a + 1.0) * cosW0)) / a0;
            _b2 = (a * ((a + 1.0) - (a - 1.0) * cosW0 - twoSqrtAAlpha)) / a0;
            _a1 = (-2.0 * ((a - 1.0) + (a + 1.0) * cosW0)) / a0;
            _a2 = ((a + 1.0) + (a - 1.0) * cosW0 - twoSqrtAAlpha) / a0;
        }

        public static float SoftLimit(double x)
        {
            if (x > 0.94) return (float)(0.94 + 0.06 * Math.Tanh((x - 0.94) / 0.06));
            if (x < -0.94) return (float)(-0.94 + 0.06 * Math.Tanh((x + 0.94) / 0.06));
            return (float)x;
        }
    }
}
