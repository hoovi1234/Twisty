using System;
using System.IO;
using System.Text;

namespace Twisty.Jarvis;

/// <summary>WAV encode/decode and mono mixdown for Jarvis. Pure functions; safe on any thread.</summary>
internal static class WavAudio
{
    /// <summary>16-bit PCM WAV of the first <paramref name="count"/> interleaved samples.</summary>
    public static byte[] Encode16(float[] samples, int count, int rate, int channels)
    {
        int dataBytes = count * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + dataBytes);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1);
            w.Write((short)channels);
            w.Write(rate);
            w.Write(rate * channels * 2);
            w.Write((short)(channels * 2));
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(dataBytes);
            for (int i = 0; i < count; i++)
            {
                float v = samples[i];
                v = v < -1f ? -1f : v > 1f ? 1f : v;
                w.Write((short)(v * 32767f));
            }
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Decodes PCM (8/16/24/32-bit) or 32-bit float WAV into interleaved floats. Streaming WAVs whose data size is
    /// unknown (0 or 0xFFFFFFFF) are read to the end. Returns null with <paramref name="error"/> set otherwise.
    /// </summary>
    public static float[]? Decode(byte[] data, out int rate, out int channels, out string? error)
    {
        rate = 0;
        channels = 0;
        error = null;
        if (data.Length < 12 || Tag(data, 0) != "RIFF" || Tag(data, 8) != "WAVE")
        {
            error = "not a WAV file";
            return null;
        }

        int format = 0, bits = 0, pos = 12;
        while (pos + 8 <= data.Length)
        {
            string id = Tag(data, pos);
            uint size = BitConverter.ToUInt32(data, pos + 4);
            int body = pos + 8;
            if (id == "fmt " && body + 16 <= data.Length)
            {
                format = BitConverter.ToUInt16(data, body);
                channels = BitConverter.ToUInt16(data, body + 2);
                rate = BitConverter.ToInt32(data, body + 4);
                bits = BitConverter.ToUInt16(data, body + 14);
                if (format == 0xFFFE && size >= 26 && body + 26 <= data.Length)
                    format = BitConverter.ToUInt16(data, body + 24);   // WAVE_FORMAT_EXTENSIBLE: sub-format GUID starts with the real tag
            }
            else if (id == "data")
            {
                if (channels <= 0 || rate <= 0 || bits <= 0)
                {
                    error = "WAV data before its format";
                    return null;
                }
                int len = size == 0 || size == uint.MaxValue || body + (long)size > data.Length ? data.Length - body : (int)size;
                return Samples(data, body, len, format, bits, out error);
            }
            if (size > int.MaxValue)
                break;
            pos = body + (int)size + (int)(size & 1);
        }
        error = "WAV has no audio data";
        return null;
    }

    private static float[]? Samples(byte[] d, int start, int len, int format, int bits, out string? error)
    {
        error = null;
        int bytes = bits / 8;
        if (bytes <= 0 || (format != 1 && format != 3) || (format == 3 && bits != 32))
        {
            error = "unsupported WAV encoding (format " + format + ", " + bits + " bit)";
            return null;
        }
        int n = len / bytes;
        var outp = new float[n];
        for (int i = 0, p = start; i < n; i++, p += bytes)
        {
            outp[i] = format == 3 ? BitConverter.ToSingle(d, p) : bytes switch
            {
                1 => (d[p] - 128) / 128f,
                2 => BitConverter.ToInt16(d, p) / 32768f,
                3 => ((d[p] << 8 | d[p + 1] << 16 | d[p + 2] << 24) >> 8) / 8388608f,
                _ => BitConverter.ToInt32(d, p) / 2147483648f,
            };
        }
        return outp;
    }

    /// <summary>Mixes interleaved audio down to mono.</summary>
    public static float[] ToMono(float[] samples, int channels)
    {
        if (channels <= 1)
            return samples;
        int frames = samples.Length / channels;
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++)
                sum += samples[f * channels + c];
            mono[f] = sum / channels;
        }
        return mono;
    }

    private static string Tag(byte[] d, int pos) => pos + 4 <= d.Length ? Encoding.ASCII.GetString(d, pos, 4) : "";
}
