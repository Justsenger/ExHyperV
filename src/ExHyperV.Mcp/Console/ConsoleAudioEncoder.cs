using System.Buffers.Binary;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed record CapturedConsoleAudio(
    byte[] WavBytes,
    int SampleRate,
    int Channels,
    int DurationMs,
    int PacketCount,
    bool HasSound,
    double PeakDb,
    double RmsDb);

internal static class ConsoleAudioEncoder
{
    private const int MaxPcmBytes = 16 * 1024 * 1024;
    private const int DownsampledRate = 16000;

    public static CapturedConsoleAudio EncodeWav(IReadOnlyList<ConsoleAudioPacket> packets, bool downsample = true)
    {
        if (packets.Count == 0)
            return new([], downsample ? DownsampledRate : 0, 1, 0, 0, false, -96.0, -96.0);

        double peakAbs = 0;
        double sumSquares = 0;
        long sampleCount = 0;

        byte[] pcm16;
        int outRate;
        int outChannels;
        double totalDurationMs = 0;
        int usedPackets = packets.Count;

        if (downsample)
        {
            // Preserve all packets even if the guest changes sample rate or channel count mid-capture.
            outRate = DownsampledRate;
            outChannels = 1;
            var chunks = new List<float[]>(packets.Count);
            int totalOutSamples = 0;

            foreach (var packet in packets)
            {
                var fmt = packet.Format;
                int bytesPerSample = fmt.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 4 : 2;
                int frameBytes = fmt.Channels * bytesPerSample;
                if (frameBytes <= 0 || fmt.SampleRate <= 0) continue;
                int frames = packet.Samples.Length / frameBytes;
                if (frames <= 0) continue;

                int outputFrames = OutputFrames(frames, fmt.SampleRate, outRate, 1);
                if (outputFrames > MaxPcmBytes / 2 - totalOutSamples) throw new ArgumentException(L.Get("Audio_PcmLimit"));
                totalDurationMs += (double)frames * 1000.0 / fmt.SampleRate;
                var mono = new float[frames];
                ReadOnlySpan<byte> span = packet.Samples;
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0;
                    int baseOffset = f * frameBytes;
                    for (int ch = 0; ch < fmt.Channels; ch++)
                    {
                        float sample = ReadNormalizedSample(span, baseOffset + ch * bytesPerSample, fmt.SampleFormat);
                        sum += sample;
                        double abs = Math.Abs(sample);
                        if (abs > peakAbs) peakAbs = abs;
                        sumSquares += (double)sample * sample;
                        sampleCount++;
                    }
                    mono[f] = sum / fmt.Channels;
                }
                float[] resampled = fmt.SampleRate == outRate ? mono : ResampleLinear(mono, fmt.SampleRate, outRate, outputFrames);
                chunks.Add(resampled);
                totalOutSamples += resampled.Length;
            }

            if (totalOutSamples == 0)
                return new([], outRate, 1, 0, packets.Count, false, -96.0, -96.0);

            pcm16 = new byte[checked(totalOutSamples * 2)];
            int offset = 0;
            foreach (var chunk in chunks)
            {
                for (int i = 0; i < chunk.Length; i++)
                {
                    short s = (short)Math.Clamp((int)Math.Round(chunk[i] * 32767.0f), short.MinValue, short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(offset, 2), s);
                    offset += 2;
                }
            }
        }
        else
        {
            ConsoleAudioFormat targetFormat = packets[^1].Format;
            int startIndex = packets.Count - 1;
            while (startIndex > 0 && packets[startIndex - 1].Format == targetFormat) startIndex--;
            usedPackets = packets.Count - startIndex;

            int srcRate = targetFormat.SampleRate;
            int srcChannels = targetFormat.Channels;
            int bytesPerSample = targetFormat.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 4 : 2;
            int frameBytes = srcChannels * bytesPerSample;

            long totalFrames = 0;
            for (int i = startIndex; i < packets.Count; i++)
                totalFrames += packets[i].Samples.Length / frameBytes;

            if (totalFrames == 0)
                return new([], srcRate, srcChannels, 0, usedPackets, false, -96.0, -96.0);

            totalDurationMs = (double)totalFrames * 1000.0 / srcRate;
            outRate = srcRate;
            outChannels = srcChannels;
            pcm16 = new byte[checked(totalFrames * srcChannels * 2)];
            int outOffset = 0;
            for (int p = startIndex; p < packets.Count; p++)
            {
                ReadOnlySpan<byte> span = packets[p].Samples;
                int totalSamples = span.Length / bytesPerSample;
                for (int i = 0; i < totalSamples; i++)
                {
                    float sample = ReadNormalizedSample(span, i * bytesPerSample, targetFormat.SampleFormat);
                    double abs = Math.Abs(sample);
                    if (abs > peakAbs) peakAbs = abs;
                    sumSquares += (double)sample * sample;
                    sampleCount++;
                    short s = (short)Math.Clamp((int)Math.Round(sample * 32767.0f), short.MinValue, short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(outOffset, 2), s);
                    outOffset += 2;
                }
            }
        }

        double rms = sampleCount > 0 ? Math.Sqrt(sumSquares / sampleCount) : 0;
        double peakDb = peakAbs > 1e-5 ? Math.Round(20.0 * Math.Log10(peakAbs), 1) : -96.0;
        double rmsDb = rms > 1e-5 ? Math.Round(20.0 * Math.Log10(rms), 1) : -96.0;
        bool hasSound = peakDb > -55.0;
        int durationMs = (int)Math.Round(totalDurationMs);

        byte[] wav = WrapPcm16Wav(pcm16, outRate, outChannels);
        return new CapturedConsoleAudio(wav, outRate, outChannels, durationMs, usedPackets, hasSound, peakDb, rmsDb);
    }

    public static (byte[] Pcm16, int SampleRate, int Channels) DecodePcm16Wav(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 44
            || wav[0] != (byte)'R' || wav[1] != (byte)'I' || wav[2] != (byte)'F' || wav[3] != (byte)'F'
            || wav[8] != (byte)'W' || wav[9] != (byte)'A' || wav[10] != (byte)'V' || wav[11] != (byte)'E')
            throw new ArgumentException(L.Get("Audio_InvalidRiffWav"));

        int offset = 12;
        int sampleRate = 0, channels = 0, bitsPerSample = 0, audioFormat = 0;
        byte[]? data = null;

        while (offset + 8 <= wav.Length)
        {
            string chunkId = System.Text.Encoding.ASCII.GetString(wav.Slice(offset, 4));
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(offset + 4, 4));
            offset += 8;
            if (chunkSize < 0 || chunkSize > wav.Length - offset) break;

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(offset, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(offset + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(offset + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(offset + 14, 2));
            }
            else if (chunkId == "data")
            {
                data = wav.Slice(offset, chunkSize).ToArray();
            }

            offset += chunkSize + (chunkSize & 1);
        }

        if (audioFormat != 1 || bitsPerSample != 16 || sampleRate is < 8000 or > 192000 || channels is < 1 or > 2 || data is null)
            throw new ArgumentException(L.Get("Audio_WavMustBePcm16"));

        return (data, sampleRate, channels);
    }

    public static byte[] ConvertPcm16Format(ReadOnlySpan<byte> srcPcm16, int srcRate, int srcChannels, int dstRate, int dstChannels)
    {
        if (srcRate is < 8000 or > 192000 || dstRate is < 8000 or > 192000 || srcChannels is < 1 or > 8 || dstChannels is < 1 or > 8)
            throw new ArgumentException(L.Get("Audio_InvalidConversionFormat"));
        int srcFrames = srcPcm16.Length / (srcChannels * 2);
        if (srcFrames <= 0) return [];
        int outputFrames = OutputFrames(srcFrames, srcRate, dstRate, dstChannels);
        if (srcRate == dstRate && srcChannels == dstChannels)
        {
            if (srcPcm16.Length > MaxPcmBytes) throw new ArgumentException(L.Get("Audio_PcmLimit"));
            return srcPcm16.ToArray();
        }

        // Downmix to mono float, resample, then expand/copy to dstChannels.
        var mono = new float[srcFrames];
        for (int f = 0; f < srcFrames; f++)
        {
            float sum = 0;
            for (int ch = 0; ch < srcChannels; ch++)
                sum += BinaryPrimitives.ReadInt16LittleEndian(srcPcm16.Slice((f * srcChannels + ch) * 2, 2)) / 32768.0f;
            mono[f] = sum / srcChannels;
        }
        float[] resampled = srcRate == dstRate ? mono : ResampleLinear(mono, srcRate, dstRate, outputFrames);
        byte[] dst = new byte[checked(resampled.Length * dstChannels * 2)];
        for (int f = 0; f < resampled.Length; f++)
        {
            short s = (short)Math.Clamp((int)Math.Round(resampled[f] * 32767.0f), short.MinValue, short.MaxValue);
            for (int ch = 0; ch < dstChannels; ch++)
                BinaryPrimitives.WriteInt16LittleEndian(dst.AsSpan((f * dstChannels + ch) * 2, 2), s);
        }
        return dst;
    }

    public static byte[] GenerateTonePcm16(int frequencyHz, int durationMs, int sampleRate, int channels)
    {
        int frames = Math.Max(1, (int)Math.Round(sampleRate * (durationMs / 1000.0)));
        byte[] pcm = new byte[checked(frames * channels * 2)];
        for (int f = 0; f < frames; f++)
        {
            short s = (short)Math.Round(Math.Sin(2.0 * Math.PI * frequencyHz * f / sampleRate) * 14000.0);
            for (int ch = 0; ch < channels; ch++)
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((f * channels + ch) * 2, 2), s);
        }
        return pcm;
    }

    private static float ReadNormalizedSample(ReadOnlySpan<byte> span, int offset, ConsoleAudioSampleFormat format)
    {
        if (format == ConsoleAudioSampleFormat.Float32LittleEndian)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset, 4));
            return float.IsFinite(value) ? Math.Clamp(value, -1.0f, 1.0f) : 0f;
        }
        return BinaryPrimitives.ReadInt16LittleEndian(span.Slice(offset, 2)) / 32768.0f;
    }

    private static int OutputFrames(int frames, int srcRate, int dstRate, int channels)
    {
        double count = srcRate == dstRate ? frames : Math.Max(1, Math.Round((double)frames * dstRate / srcRate));
        if (count > MaxPcmBytes / (2 * channels)) throw new ArgumentException(L.Get("Audio_PcmLimit"));
        return (int)count;
    }

    private static float[] ResampleLinear(float[] input, int srcRate, int dstRate, int dstLen)
    {
        var output = new float[dstLen];
        double ratio = (double)srcRate / dstRate;
        for (int i = 0; i < dstLen; i++)
        {
            double pos = i * ratio;
            int idx = (int)pos;
            double frac = pos - idx;
            float a = input[Math.Min(idx, input.Length - 1)];
            float b = input[Math.Min(idx + 1, input.Length - 1)];
            output[i] = (float)(a + (b - a) * frac);
        }
        return output;
    }

    private static byte[] WrapPcm16Wav(byte[] pcm16, int sampleRate, int channels)
    {
        var wav = new byte[44 + pcm16.Length];
        Span<byte> header = wav.AsSpan(0, 44);
        header[0] = (byte)'R'; header[1] = (byte)'I'; header[2] = (byte)'F'; header[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], 36 + pcm16.Length);
        header[8] = (byte)'W'; header[9] = (byte)'A'; header[10] = (byte)'V'; header[11] = (byte)'E';
        header[12] = (byte)'f'; header[13] = (byte)'m'; header[14] = (byte)'t'; header[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(header[16..20], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..22], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..24], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..32], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..34], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..36], 16);
        header[36] = (byte)'d'; header[37] = (byte)'a'; header[38] = (byte)'t'; header[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(header[40..44], pcm16.Length);
        Buffer.BlockCopy(pcm16, 0, wav, 44, pcm16.Length);
        return wav;
    }
}
