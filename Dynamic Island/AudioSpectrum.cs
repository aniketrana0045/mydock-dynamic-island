using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DockIsland
{
    sealed class SpectrumAnalyzer
    {
        internal const int BandCount = 6, DetailedBandCount = 15, FrameSize = 4096;
        const int CompactFrameSize = 2048;
        static readonly int[] BandEdges = { 32, 52, 85, 140, 205, 300, 440, 650, 950, 1400, 2050, 3040, 4500, 7100, 11300, 18000 };
        static readonly int[] PlayerBandEnds = { 2, 4, 7, 10, 12, DetailedBandCount };
        static readonly Transform RegularTransform = new Transform(FrameSize), CompactTransform = new Transform(CompactFrameSize);
        internal sealed class Frame
        {
            internal readonly double[] Bands = new double[BandCount];
            internal readonly double[] DetailedBands = new double[DetailedBandCount];
        }

        internal static readonly Frame Silence = new Frame();
        readonly int frameSize;
        readonly bool compact;
        readonly Transform transform;
        readonly float[] left, right;
        readonly double[] real, imaginary;
        readonly int[] bandForBin;
        readonly double[] energy = new double[DetailedBandCount];
        int write, framesUntilAnalysis;
        public Frame Levels { get; private set; }

        sealed class Transform
        {
            internal readonly double[] Window, Cosine, Sine;
            internal readonly int[] Reversed;

            internal Transform(int size)
            {
                Window = new double[size];
                Reversed = new int[size];
                Cosine = new double[size / 2];
                Sine = new double[size / 2];
                for (int i = 0; i < size; i++)
                {
                    Window[i] = .5 - .5 * Math.Cos(2 * Math.PI * i / (size - 1));
                    for (int value = i, mask = size; mask > 1; value >>= 1, mask >>= 1)
                        Reversed[i] = (Reversed[i] << 1) | (value & 1);
                }
                for (int i = 0; i < Cosine.Length; i++)
                {
                    Cosine[i] = Math.Cos(-2 * Math.PI * i / size);
                    Sine[i] = Math.Sin(-2 * Math.PI * i / size);
                }
            }
        }

        public SpectrumAnalyzer(int sampleRate, bool compact = false)
        {
            this.compact = compact;
            frameSize = compact ? CompactFrameSize : FrameSize;
            if (compact)
                while (sampleRate > frameSize * 24) frameSize *= 2;
            transform = frameSize == CompactFrameSize ? CompactTransform : frameSize == FrameSize ? RegularTransform : new Transform(frameSize);
            left = new float[frameSize];
            right = new float[frameSize];
            real = new double[frameSize];
            imaginary = new double[frameSize];
            bandForBin = new int[frameSize / 2];
            framesUntilAnalysis = frameSize;
            Levels = Silence;
            int band = 0;
            for (int bin = 0; bin < bandForBin.Length; bin++)
            {
                double frequency = (double)bin * sampleRate / frameSize;
                while (band < DetailedBandCount && frequency >= BandEdges[band + 1]) band++;
                bandForBin[bin] = frequency >= BandEdges[0] && band < DetailedBandCount ? band : -1;
            }
        }

        public void Add(float first, float second)
        {
            left[write] = first;
            right[write] = second;
            write = (write + 1) & (frameSize - 1);
            if (--framesUntilAnalysis == 0)
            {
                Analyze();
                framesUntilAnalysis = frameSize / 4;
            }
        }

        public void Reset()
        {
            write = 0;
            framesUntilAnalysis = frameSize;
            Levels = Silence;
        }

        void Analyze()
        {
            Array.Clear(energy, 0, energy.Length);
            AddChannelEnergy(left);
            AddChannelEnergy(right);
            var result = new Frame();
            int first = 0;
            for (int band = 0; band < BandCount; band++)
            {
                double total = 0;
                int end = PlayerBandEnds[band];
                for (int i = first; i < end; i++)
                {
                    total += energy[i];
                    if (!compact) result.DetailedBands[i] = NormalizeEnergy(energy[i]);
                }
                result.Bands[band] = NormalizeEnergy(total);
                first = end;
            }
            Levels = result;
        }

        double NormalizeEnergy(double energy)
        {
            double peakEquivalent = Math.Sqrt(energy / 2) * (4.0 / (frameSize * Math.Sqrt(1.5)));
            double decibels = 20 * Math.Log10(Math.Max(1e-9, peakEquivalent));
            // Reserve headroom for louder beats and keep quiet background noise low.
            double level = Math.Max(0, Math.Min(1, (decibels + 50) / 54));
            return Math.Pow(level, 1.23);
        }

        void AddChannelEnergy(float[] input)
        {
            for (int i = 0; i < frameSize; i++)
            {
                real[transform.Reversed[i]] = input[(write + i) & (frameSize - 1)] * transform.Window[i];
                imaginary[transform.Reversed[i]] = 0;
            }
            for (int span = 2; span <= frameSize; span <<= 1)
            {
                int half = span / 2, stride = frameSize / span;
                for (int start = 0; start < frameSize; start += span)
                    for (int i = 0; i < half; i++)
                    {
                        int first = start + i, second = first + half, twiddle = i * stride;
                        double r = real[second] * transform.Cosine[twiddle] - imaginary[second] * transform.Sine[twiddle];
                        double im = real[second] * transform.Sine[twiddle] + imaginary[second] * transform.Cosine[twiddle];
                        real[second] = real[first] - r;
                        imaginary[second] = imaginary[first] - im;
                        real[first] += r;
                        imaginary[first] += im;
                    }
            }
            for (int bin = 1; bin < bandForBin.Length; bin++)
            {
                int band = bandForBin[bin];
                if (band >= 0) energy[band] += real[bin] * real[bin] + imaginary[bin] * imaginary[bin];
            }
        }
    }

    // Samples the default render device in shared loopback mode and keeps only frequency-band levels.
    sealed class AudioSpectrumCapture
    {
        const int SharedLoopback = 0x00020000;
        const uint SilentPacket = 2, DiscontinuousPacket = 1;
        const int PollMilliseconds = 12;
        volatile bool stopped, capturing, receivedPackets;
        volatile SpectrumAnalyzer.Frame levels = SpectrumAnalyzer.Silence;
        volatile double[] compactBands = SpectrumAnalyzer.Silence.Bands;

        public SpectrumAnalyzer.Frame Levels { get { return levels; } }
        public double[] CompactBands { get { return compactBands; } }
        public bool IsCapturing { get { return capturing; } }
        public bool ReceivedPackets { get { return receivedPackets; } }

        public AudioSpectrumCapture()
        {
            var worker = new Thread(Capture) { IsBackground = true, Name = "Music spectrum" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        public void Stop() { stopped = true; }

        void Capture()
        {
            while (!stopped)
            {
                int waitSteps = 15;
                try { AudioVolume.WithDefaultDevice(device => { CaptureDevice(device); return true; }); }
                catch (COMException) { }
                catch (NotSupportedException) { waitSteps = 80; }
                finally
                {
                    capturing = false;
                    levels = SpectrumAnalyzer.Silence;
                    compactBands = SpectrumAnalyzer.Silence.Bands;
                }
                for (int i = 0; i < waitSteps && !stopped; i++) Thread.Sleep(25);
            }
        }

        void CaptureDevice(AudioVolume.Device device)
        {
            string deviceId;
            device.GetId(out deviceId);
            object audioObject = null, captureObject = null;
            IntPtr format = IntPtr.Zero;
            IAudioClient client = null;
            bool started = false;
            try
            {
                var audioId = typeof(IAudioClient).GUID;
                device.Activate(ref audioId, 23, IntPtr.Zero, out audioObject);
                client = (IAudioClient)audioObject;
                client.GetMixFormat(out format);
                var mix = new SampleFormat(format);
                var session = Guid.Empty;
                client.Initialize(0, SharedLoopback, 1000000, 0, format, ref session);
                var captureId = typeof(IAudioCaptureClient).GUID;
                client.GetService(ref captureId, out captureObject);
                client.Start();
                capturing = started = true;
                CapturePackets((IAudioCaptureClient)captureObject, deviceId, mix);
            }
            finally
            {
                if (started)
                {
                    try { client.Stop(); }
                    catch (COMException) { }
                }
                if (captureObject != null) Marshal.ReleaseComObject(captureObject);
                if (audioObject != null) Marshal.ReleaseComObject(audioObject);
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            }
        }

        void CapturePackets(IAudioCaptureClient capture, string deviceId, SampleFormat mix)
        {
            var spectrum = new SpectrumAnalyzer(mix.SampleRate);
            var compactSpectrum = new SpectrumAnalyzer(mix.SampleRate, compact: true);
            var buffer = new byte[0];
            var clock = Stopwatch.StartNew();
            long lastPacket = 0, nextDeviceCheck = 1000;
            while (!stopped)
            {
                uint pending;
                capture.GetNextPacketSize(out pending);
                bool anyAudio = false;
                while (!stopped && pending > 0)
                {
                    IntPtr samples;
                    uint frames, flags;
                    bool silent;
                    capture.GetBuffer(out samples, out frames, out flags, IntPtr.Zero, IntPtr.Zero);
                    try
                    {
                        if ((flags & DiscontinuousPacket) != 0)
                        {
                            spectrum.Reset();
                            compactSpectrum.Reset();
                        }
                        if (frames > mix.SampleRate) throw new NotSupportedException("Unexpected audio packet size.");
                        int size = (int)frames * mix.FrameBytes;
                        silent = (flags & SilentPacket) != 0 || samples == IntPtr.Zero;
                        bool skipSilent = silent && levels == SpectrumAnalyzer.Silence && compactBands == SpectrumAnalyzer.Silence.Bands;
                        if (!skipSilent)
                        {
                            if (!silent)
                            {
                                if (buffer.Length < size) buffer = new byte[size];
                                Marshal.Copy(samples, buffer, 0, size);
                            }
                            for (int frame = 0; frame < size; frame += mix.FrameBytes)
                            {
                                float first = silent ? 0 : mix.Read(buffer, frame);
                                float second = mix.Channels == 1 || silent ? first : mix.Read(buffer, frame + mix.SampleBytes);
                                if (!silent && mix.Channels > 2)
                                {
                                    float surround = 0;
                                    for (int channel = 2; channel < mix.Channels; channel++)
                                        surround += mix.Read(buffer, frame + channel * mix.SampleBytes);
                                    surround /= mix.Channels - 2;
                                    first += surround * .5f;
                                    second += surround * .5f;
                                }
                                spectrum.Add(first, second);
                                compactSpectrum.Add(first, second);
                            }
                        }
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    if (!silent)
                    {
                        levels = spectrum.Levels;
                        compactBands = compactSpectrum.Levels.Bands;
                        receivedPackets = true;
                        anyAudio = true;
                        lastPacket = clock.ElapsedMilliseconds;
                    }
                    capture.GetNextPacketSize(out pending);
                }
                long now = clock.ElapsedMilliseconds;
                if (now - lastPacket > 130 && (levels != SpectrumAnalyzer.Silence || compactBands != SpectrumAnalyzer.Silence.Bands))
                {
                    spectrum.Reset();
                    compactSpectrum.Reset();
                    levels = SpectrumAnalyzer.Silence;
                    compactBands = SpectrumAnalyzer.Silence.Bands;
                }
                if (now >= nextDeviceCheck)
                {
                    nextDeviceCheck = now + 1000;
                    bool same = AudioVolume.WithDefaultDevice(current => {
                        string id;
                        current.GetId(out id);
                        return String.Equals(deviceId, id, StringComparison.Ordinal);
                    });
                    if (!same) return;
                }
                Thread.Sleep(anyAudio ? PollMilliseconds : 25);
            }
        }

        sealed class SampleFormat
        {
            public readonly int Channels, SampleRate, FrameBytes, SampleBytes;
            readonly bool floating;

            public SampleFormat(IntPtr format)
            {
                ushort tag = (ushort)Marshal.ReadInt16(format);
                Channels = (ushort)Marshal.ReadInt16(format, 2);
                SampleRate = Marshal.ReadInt32(format, 4);
                FrameBytes = (ushort)Marshal.ReadInt16(format, 12);
                int bits = (ushort)Marshal.ReadInt16(format, 14);
                if (tag == 0xFFFE && (ushort)Marshal.ReadInt16(format, 16) >= 22)
                    tag = (ushort)Marshal.ReadInt16(format, 24);
                floating = tag == 3;
                SampleBytes = bits / 8;
                if (Channels < 1 || Channels > 32 || SampleRate < 8000 || SampleRate > 384000
                    || FrameBytes != Channels * SampleBytes
                    || !(floating ? bits == 32 || bits == 64 : tag == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32)))
                    throw new NotSupportedException("Unsupported audio mix format.");
            }

            public float Read(byte[] bytes, int offset)
            {
                if (floating)
                {
                    double value = SampleBytes == 4 ? BitConverter.ToSingle(bytes, offset) : BitConverter.ToDouble(bytes, offset);
                    return Double.IsNaN(value) ? 0 : (float)Math.Max(-1, Math.Min(1, value));
                }
                switch (SampleBytes)
                {
                    case 1: return (bytes[offset] - 128) / 128f;
                    case 2: return BitConverter.ToInt16(bytes, offset) / 32768f;
                    case 3:
                        int value = bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16;
                        return (value << 8 >> 8) / 8388608f;
                    default: return BitConverter.ToInt32(bytes, offset) / 2147483648f;
                }
            }
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            void Initialize(int shareMode, int flags, long duration, long period, IntPtr format, ref Guid session);
            void GetBufferSize(out uint frames);
            void GetStreamLatency(out long latency);
            void GetCurrentPadding(out uint frames);
            void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            void GetMixFormat(out IntPtr format);
            void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            void GetBuffer(out IntPtr samples, out uint frames, out uint flags, IntPtr position, IntPtr timestamp);
            void ReleaseBuffer(uint frames);
            void GetNextPacketSize(out uint frames);
        }
    }
}
