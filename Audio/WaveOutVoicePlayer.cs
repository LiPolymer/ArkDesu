using System.Runtime.InteropServices;

namespace ArkDesu.Audio;

/// <summary>
/// Minimal zero-dependency Windows waveOut PCM player for 16-bit RIFF/WAVE buffers
/// produced by <see cref="ArkSpine.Core.Playback.VoiceDecoder.DecodeOgg"/>.
/// </summary>
internal sealed class WaveOutVoicePlayer : IDisposable {
    readonly Lock _gate = new();
    CancellationTokenSource? _active;
    bool _disposed;

    public void PlayWav(byte[] wavBytes, double volumePercent) {
        if (!OperatingSystem.IsWindows() || wavBytes.Length <= 44)
            return;

        double gain = Math.Clamp(volumePercent / 100.0, 0.0, 1.0);
        if (gain <= 0.001)
            return;

        CancellationTokenSource cts;
        lock (_gate) {
            if (_disposed)
                return;
            _active?.Cancel();
            _active?.Dispose();
            cts = new CancellationTokenSource();
            _active = cts;
        }

        var token = cts.Token;
        _ = Task.Run(() => PlayCore(wavBytes, gain, token), CancellationToken.None);
    }

    public void Stop() {
        lock (_gate) {
            _active?.Cancel();
            _active?.Dispose();
            _active = null;
        }
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed)
                return;
            _disposed = true;
            _active?.Cancel();
            _active?.Dispose();
            _active = null;
        }
    }

    static unsafe void PlayCore(byte[] wav, double gain, CancellationToken token) {
        if (wav.Length <= 44 || wav[0] != (byte)'R' || wav[1] != (byte)'I' || wav[2] != (byte)'F' || wav[3] != (byte)'F')
            return;

        ushort channels = BitConverter.ToUInt16(wav, 22);
        uint sampleRate = BitConverter.ToUInt32(wav, 24);
        ushort bitsPerSample = BitConverter.ToUInt16(wav, 34);
        if (channels is < 1 or > 2 || bitsPerSample != 16 || sampleRate is < 8000 or > 96000)
            return;

        int pcmLength = wav.Length - 44;
        var pcm = new byte[pcmLength];
        if (gain >= 0.999) {
            Buffer.BlockCopy(wav, 44, pcm, 0, pcmLength);
        } else {
            for (int i = 0; i + 1 < pcmLength; i += 2) {
                short sample = (short)(wav[44 + i] | (wav[44 + i + 1] << 8));
                short scaled = (short)Math.Clamp(Math.Round(sample * gain), short.MinValue, short.MaxValue);
                pcm[i] = (byte)(scaled & 0xFF);
                pcm[i + 1] = (byte)((scaled >> 8) & 0xFF);
            }
        }

        var format = new WaveFormatEx {
            FormatTag = 1,
            Channels = channels,
            SamplesPerSec = sampleRate,
            BitsPerSample = bitsPerSample,
            BlockAlign = (ushort)(channels * (bitsPerSample / 8)),
            AvgBytesPerSec = sampleRate * (uint)(channels * (bitsPerSample / 8)),
            Size = 0
        };

        nint hWaveOut = 0;
        if (WaveOutOpen(out hWaveOut, -1, ref format, 0, 0, 0) != 0 || hWaveOut == 0)
            return;

        var handle = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        var header = new WaveHdr {
            Data = handle.AddrOfPinnedObject(),
            BufferLength = (uint)pcm.Length
        };
        bool prepared = false;
        try {
            if (WaveOutPrepareHeader(hWaveOut, ref header, (uint)sizeof(WaveHdr)) != 0)
                return;
            prepared = true;

            if (WaveOutWrite(hWaveOut, ref header, (uint)sizeof(WaveHdr)) != 0)
                return;

            while ((header.Flags & WhdrDone) == 0) {
                if (token.IsCancellationRequested) {
                    WaveOutReset(hWaveOut);
                    break;
                }
                Thread.Sleep(15);
            }
        } finally {
            if (prepared)
                WaveOutUnprepareHeader(hWaveOut, ref header, (uint)sizeof(WaveHdr));
            WaveOutClose(hWaveOut);
            handle.Free();
        }
    }

    const uint WhdrDone = 0x00000001;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormatEx {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    [DllImport("winmm.dll", EntryPoint = "waveOutOpen")]
    static extern int WaveOutOpen(out nint hWaveOut, int deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    static extern int WaveOutPrepareHeader(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveOutWrite")]
    static extern int WaveOutWrite(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveOutReset")]
    static extern int WaveOutReset(nint hWaveOut);

    [DllImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    static extern int WaveOutUnprepareHeader(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveOutClose")]
    static extern int WaveOutClose(nint hWaveOut);
}
