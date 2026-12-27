using System.Text;

namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// Minimal RIFF/WAVE reader (PCM 8/16/24/32-bit, IEEE float, WAVE_FORMAT_EXTENSIBLE)
/// with downmix to mono, plus a 16-bit mono writer. Compressed formats are
/// decoded by the UI layer through Media Foundation instead.
/// </summary>
public static class WavFile
{
    public static AudioBuffer Read(string path) => Read(File.ReadAllBytes(path));

    public static AudioBuffer Read(byte[] bytes)
    {
        if (bytes.Length < 44 ||
            Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
            throw new InvalidDataException("WAVファイルではありません。");

        int format = 0, channels = 0, sampleRate = 0, bitsPerSample = 0;
        int dataOffset = -1, dataLength = 0;

        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            string chunkId = Encoding.ASCII.GetString(bytes, offset, 4);
            int chunkSize = BitConverter.ToInt32(bytes, offset + 4);
            int chunkStart = offset + 8;
            if (chunkSize < 0 || chunkStart + chunkSize > bytes.Length)
                chunkSize = Math.Max(0, bytes.Length - chunkStart);

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                format = BitConverter.ToUInt16(bytes, chunkStart);
                channels = BitConverter.ToUInt16(bytes, chunkStart + 2);
                sampleRate = BitConverter.ToInt32(bytes, chunkStart + 4);
                bitsPerSample = BitConverter.ToUInt16(bytes, chunkStart + 14);
                if (format == 0xFFFE && chunkSize >= 40)
                {
                    // SubFormat GUID starts at byte 24; its first two bytes
                    // carry the real format tag (1 = PCM, 3 = float).
                    format = BitConverter.ToUInt16(bytes, chunkStart + 24);
                }
            }
            else if (chunkId == "data")
            {
                dataOffset = chunkStart;
                dataLength = chunkSize;
            }

            offset = chunkStart + chunkSize + (chunkSize & 1);
        }

        if (dataOffset < 0 || channels <= 0 || sampleRate <= 0)
            throw new InvalidDataException("WAVファイルの形式を読み取れませんでした。");
        if (format is not (1 or 3))
            throw new InvalidDataException($"未対応のWAV形式です (format={format})。");

        int bytesPerSample = bitsPerSample / 8;
        if (bytesPerSample is < 1 or > 8 || (format == 1 && bytesPerSample > 4))
            throw new InvalidDataException($"未対応のビット深度です ({bitsPerSample}bit)。");

        int frameCount = dataLength / (bytesPerSample * channels);
        var samples = new float[frameCount];
        for (int frame = 0; frame < frameCount; frame++)
        {
            double sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                int position = dataOffset + (frame * channels + channel) * bytesPerSample;
                sum += ReadSample(bytes, position, format, bitsPerSample);
            }
            samples[frame] = (float)(sum / channels);
        }

        return new AudioBuffer(samples, sampleRate, channels);
    }

    private static double ReadSample(byte[] bytes, int position, int format, int bitsPerSample)
    {
        if (format == 3)
        {
            return bitsPerSample == 64
                ? BitConverter.ToDouble(bytes, position)
                : BitConverter.ToSingle(bytes, position);
        }
        return bitsPerSample switch
        {
            8 => (bytes[position] - 128) / 128.0,
            16 => BitConverter.ToInt16(bytes, position) / 32768.0,
            24 => ((bytes[position] | bytes[position + 1] << 8 | (sbyte)bytes[position + 2] << 16)
                   / 8388608.0),
            32 => BitConverter.ToInt32(bytes, position) / 2147483648.0,
            _ => 0,
        };
    }

    /// <summary>Writes mono samples as a 16-bit PCM WAV file.</summary>
    public static byte[] Write(AudioBuffer buffer)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        int dataLength = buffer.Samples.Length * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(buffer.SampleRate);
        writer.Write(buffer.SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        foreach (float sample in buffer.Samples)
        {
            short value = (short)Math.Clamp(Math.Round(sample * 32767), short.MinValue, short.MaxValue);
            writer.Write(value);
        }
        writer.Flush();
        return stream.ToArray();
    }
}
