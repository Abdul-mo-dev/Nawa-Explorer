using System.Buffers.Binary;
using System.Text;

namespace Nawa.Documents;

/// <summary>Validated, bounded PCM WAV for recorded narration. Durations count samples, so pauses do not add silence.</summary>
public static class NarrationAudio
{
    public const int SampleRate = 16000;
    public const int BytesPerSecond = SampleRate * 2;
    public const int MaximumPcmBytes = PresentationMedia.MaximumBytes - 44;
    public static byte[] FromPcm(ReadOnlySpan<byte> samples)
    {
        if (samples.Length is < 2 or > MaximumPcmBytes || samples.Length % 2 != 0) throw new ArgumentException("Narration requires complete 16-bit mono samples within the embedded-media limit.");
        var data = new byte[samples.Length + 44]; Encoding.ASCII.GetBytes("RIFF").CopyTo(data, 0); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), data.Length - 8); Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(data, 8);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 16); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 1); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 1); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24), SampleRate); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), BytesPerSecond); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 2); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 16); Encoding.ASCII.GetBytes("data").CopyTo(data, 36); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), samples.Length); samples.CopyTo(data.AsSpan(44)); return data;
    }
    public static double? WaveDurationMilliseconds(byte[] bytes)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return null;
        if (bytes.Length > PresentationMedia.MaximumBytes || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != bytes.Length - 8) throw new InvalidDataException("The narration WAV RIFF size is invalid.");
        uint byteRate = 0; ushort blockAlign = 0; long sampleBytes = 0; var formatSeen = false;
        for (var offset = 12; offset < bytes.Length;)
        {
            if (bytes.Length - offset < 8) throw new InvalidDataException("The narration WAV chunk header is incomplete."); var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4)); var start = offset + 8;
            if (length > bytes.Length - start) throw new InvalidDataException("A narration WAV chunk exceeds its container.");
            if (bytes.AsSpan(offset, 4).SequenceEqual("fmt "u8))
            {
                if (formatSeen) throw new InvalidDataException("The narration WAV contains conflicting format chunks."); formatSeen = true;
                if (length < 16) throw new InvalidDataException("The narration WAV format is incomplete."); var format = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(start)); var channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(start + 2)); var rate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(start + 4)); byteRate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(start + 8)); blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(start + 12)); var bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(start + 14));
                if (format is not (1 or 3) || channels is < 1 or > 8 || rate is < 8000 or > 192000 || bits is not (8 or 16 or 24 or 32) || format == 3 && bits != 32 || blockAlign != channels * bits / 8 || byteRate != rate * blockAlign) throw new DocumentOperationException("NARRATION_FORMAT", "Use a PCM or 32-bit floating-point WAV file with consistent channel, sample rate and byte-rate metadata.");
            }
            if (bytes.AsSpan(offset, 4).SequenceEqual("data"u8)) sampleBytes += length;
            offset = checked(start + (int)length + (int)(length & 1)); if (offset > bytes.Length) throw new InvalidDataException("A narration WAV chunk is missing its padding byte.");
        }
        if (byteRate == 0 || blockAlign == 0 || sampleBytes <= 0 || sampleBytes % blockAlign != 0) throw new InvalidDataException("The narration WAV has no complete PCM audio samples."); return sampleBytes * 1000d / byteRate;
    }
}
