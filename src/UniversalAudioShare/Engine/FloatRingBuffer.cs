using System;

namespace UniversalAudioShare.Engine
{
    /// <summary>
    /// Thread-safe circular buffer storing interleaved float32 audio frames with drift clamping and delay support.
    /// </summary>
    public class FloatRingBuffer
    {
        private readonly float[] _buffer;
        private readonly int _capacityFrames;
        private readonly int _channels;
        private readonly object _sync = new object();

        private int _readPos;
        private int _writePos;
        private int _bufferedFrames;

        public int Channels { get { return _channels; } }
        public int CapacityFrames { get { return _capacityFrames; } }

        public int BufferedFrames
        {
            get { lock (_sync) { return _bufferedFrames; } }
        }

        public long UnderrunCount { get; private set; }
        public long OverrunTrimCount { get; private set; }

        public FloatRingBuffer(int capacityFrames, int channels)
        {
            if (capacityFrames <= 0) throw new ArgumentOutOfRangeException("capacityFrames");
            if (channels <= 0) throw new ArgumentOutOfRangeException("channels");

            _capacityFrames = capacityFrames;
            _channels = channels;
            _buffer = new float[capacityFrames * channels];
        }

        public void Clear()
        {
            lock (_sync)
            {
                _readPos = 0;
                _writePos = 0;
                _bufferedFrames = 0;
            }
        }

        /// <summary>
        /// Pre-fills silence frames to establish a target playback delay buffer.
        /// </summary>
        public void PrefillSilence(int frames)
        {
            if (frames <= 0) return;
            lock (_sync)
            {
                int toAdd = Math.Min(frames, _capacityFrames - _bufferedFrames);
                for (int i = 0; i < toAdd; i++)
                {
                    int offset = _writePos * _channels;
                    Array.Clear(_buffer, offset, _channels);
                    _writePos++;
                    if (_writePos == _capacityFrames) _writePos = 0;
                }
                _bufferedFrames += toAdd;
            }
        }

        /// <summary>
        /// Writes interleaved float32 frames into the ring buffer, trimming oldest frames if maxQueuedFrames is exceeded.
        /// </summary>
        public void Write(float[] data, int frameCount, int maxQueuedFrames)
        {
            if (data == null || frameCount <= 0) return;

            lock (_sync)
            {
                if (frameCount > _capacityFrames)
                {
                    int skip = frameCount - _capacityFrames;
                    int srcOffset = skip * _channels;
                    int copyFrames = _capacityFrames;
                    _readPos = 0;
                    _writePos = 0;
                    _bufferedFrames = copyFrames;
                    Array.Copy(data, srcOffset, _buffer, 0, copyFrames * _channels);
                    OverrunTrimCount++;
                    return;
                }

                // Make room if overflowing physical capacity
                int overflow = (_bufferedFrames + frameCount) - _capacityFrames;
                if (overflow > 0)
                {
                    _readPos = (_readPos + overflow) % _capacityFrames;
                    _bufferedFrames -= overflow;
                    OverrunTrimCount++;
                }

                int firstPart = Math.Min(frameCount, _capacityFrames - _writePos);
                Array.Copy(data, 0, _buffer, _writePos * _channels, firstPart * _channels);
                int remaining = frameCount - firstPart;
                if (remaining > 0)
                {
                    Array.Copy(data, firstPart * _channels, _buffer, 0, remaining * _channels);
                }
                _writePos = (_writePos + frameCount) % _capacityFrames;
                _bufferedFrames += frameCount;

                // Soft-clamp drift if buffer grew well past target maxQueuedFrames (e.g. clock skew)
                if (maxQueuedFrames > 0 && _bufferedFrames > maxQueuedFrames)
                {
                    int trim = _bufferedFrames - maxQueuedFrames;
                    _readPos = (_readPos + trim) % _capacityFrames;
                    _bufferedFrames -= trim;
                    OverrunTrimCount++;
                }
            }
        }

        /// <summary>
        /// Reads exactly requestedFrames into dest (padded with silence on underrun). Returns frames actually read from audio data.
        /// </summary>
        public int Read(float[] dest, int requestedFrames)
        {
            if (dest == null || requestedFrames <= 0) return 0;

            lock (_sync)
            {
                int available = Math.Min(requestedFrames, _bufferedFrames);
                if (available > 0)
                {
                    int firstPart = Math.Min(available, _capacityFrames - _readPos);
                    Array.Copy(_buffer, _readPos * _channels, dest, 0, firstPart * _channels);
                    int remaining = available - firstPart;
                    if (remaining > 0)
                    {
                        Array.Copy(_buffer, 0, dest, firstPart * _channels, remaining * _channels);
                    }
                    _readPos = (_readPos + available) % _capacityFrames;
                    _bufferedFrames -= available;
                }

                if (available < requestedFrames)
                {
                    Array.Clear(dest, available * _channels, (requestedFrames - available) * _channels);
                    UnderrunCount++;
                }

                return available;
            }
        }
    }
}
