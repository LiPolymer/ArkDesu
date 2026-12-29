using ArkSpine.Core.Catalog;
using NVorbis;

namespace ArkSpine.Core.Playback;

public static class VoiceDecoder
{
    // Decode only the requested interval from a combined Vorbis track. A finite WAV stream
    // keeps long/paused UI frames from running into the next line.
    public static byte[] DecodeOgg(byte[] data, ClipRange? clip, CancellationToken token)
    {
        using var input = new MemoryStream(data, writable: false);
        using var vorbis = new VorbisReader(input, false);
        int channels = vorbis.Channels;
        int rate = vorbis.SampleRate;
        if (channels is < 1 or > 2 || rate is < 8000 or > 96000)
            throw new InvalidDataException("仅支持单声道或双声道语音。");
        double start = clip?.Start ?? 0;
        double duration = clip?.Duration ?? vorbis.TotalTime.TotalSeconds;
        if (!double.IsFinite(start + duration) || start < 0 || duration is <= 0 or > 30)
            throw new InvalidDataException("语音片段应在 30 秒以内。");
        long first = (long)Math.Round(start * rate);
        long last = Math.Min(vorbis.TotalSamples, (long)Math.Round((start + duration) * rate));
        if (last <= first) throw new InvalidDataException("语音时间超出范围。");
        vorbis.SamplePosition = first;
        int remaining = checked((int)(last - first) * channels);
        using var output = new MemoryStream(44 + remaining * 2);
        using var writer = new BinaryWriter(output);
        output.Position = 44;
        float[] samples = new float[8192];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int read = vorbis.ReadSamples(samples, 0, Math.Min(remaining, samples.Length));
            if (read == 0) break;
            for (int i = 0; i < read; ++i)
                writer.Write((short)Math.Round(Math.Clamp(samples[i], -1, 1) * 32767));
            remaining -= read;
        }
        if (output.Length <= 44) throw new InvalidDataException("语音片段为空。");
        output.Position = 0;
        writer.Write("RIFF"u8);
        writer.Write((int)output.Length - 8);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write((int)output.Length - 44);
        return output.ToArray();
    }
}
