#nullable enable
using System.Buffers.Binary;
using System.IO;

namespace Serene.Desktop.Voice;

// 16-bit PCM WAV, enough for the voice features (V1, V2): the recorder writes 16 kHz mono for ASR,
// and the TTS server returns its own rate (48 kHz, 2 channels for MOSS-TTS-Nano).
internal sealed class VoiceWav
{
    public VoiceWav(int sampleRate, int channels, short[] samples)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        SampleRate = sampleRate;
        Channels = channels;
        Samples = samples ?? throw new ArgumentNullException(nameof(samples));
    }

    public int SampleRate { get; }
    public int Channels { get; }
    // Interleaved samples (frame 0 channel 0, frame 0 channel 1, ...).
    public short[] Samples { get; }
    public int FrameCount => Samples.Length / Channels;
    public TimeSpan Duration => TimeSpan.FromSeconds((double)FrameCount / SampleRate);

    public byte[] ToBytes()
    {
        int dataBytes = Samples.Length * 2;
        var bytes = new byte[44 + dataBytes];
        Span<byte> span = bytes;
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)Channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * Channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(Channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);
        for (int i = 0; i < Samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], Samples[i]);
        return bytes;
    }

    // Reads a 16-bit PCM WAV; skips chunks other than "fmt " and "data". Throws InvalidDataException otherwise.
    public static VoiceWav Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Not a RIFF/WAVE file.");
        int position = 12;
        int sampleRate = 0, channels = 0, bits = 0, format = 0;
        while (position + 8 <= bytes.Length)
        {
            ReadOnlySpan<byte> id = bytes.Slice(position, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes[(position + 4)..]);
            int body = position + 8;
            if (size < 0 || size > bytes.Length - body)
            {
                // Streams sometimes leave the data size unset; take what is there.
                if (id.SequenceEqual("data"u8)) size = bytes.Length - body;
                else throw new InvalidDataException("Truncated WAV chunk.");
            }
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16) throw new InvalidDataException("Short fmt chunk.");
                format = BinaryPrimitives.ReadInt16LittleEndian(bytes[body..]);
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes[(body + 2)..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes[(body + 4)..]);
                bits = BinaryPrimitives.ReadInt16LittleEndian(bytes[(body + 14)..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (format != 1 && format != unchecked((short)0xFFFE)) throw new InvalidDataException("Only PCM WAV is supported.");
                if (bits != 16) throw new InvalidDataException("Only 16-bit WAV is supported.");
                if (channels <= 0 || sampleRate <= 0) throw new InvalidDataException("fmt chunk missing before data.");
                int count = size / 2;
                count -= count % channels;
                var samples = new short[count];
                for (int i = 0; i < count; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes[(body + i * 2)..]);
                return new VoiceWav(sampleRate, channels, samples);
            }
            long next = (long)body + size + (size & 1);
            if (next > bytes.Length) break;
            position = (int)next;
        }
        throw new InvalidDataException("WAV has no data chunk.");
    }

    // Average of the channels, as floats in -1..1 (for the mouth envelope).
    public float[] ToMonoFloats()
    {
        var mono = new float[FrameCount];
        for (int frame = 0; frame < mono.Length; frame++)
        {
            int sum = 0;
            for (int c = 0; c < Channels; c++) sum += Samples[frame * Channels + c];
            mono[frame] = sum / (float)Channels / 32768f;
        }
        return mono;
    }
}
