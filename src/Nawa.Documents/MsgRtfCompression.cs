using System.Buffers.Binary;
using System.Text;

namespace Nawa.Documents;

/// <summary>
/// Managed MS-OXRTFCP decoder, implemented from the published protocol, sections 2.1/2.2.
/// https://learn.microsoft.com/openspecs/exchange_server_protocols/ms-oxrtfcp/592e0b55-8b86-45ae-b9d1-b4830e2969ea
/// </summary>
public static class MsgRtfCompression
{
    private static readonly byte[] InitialDictionary = Encoding.ASCII.GetBytes("{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx");
    public static byte[] Decode(ReadOnlySpan<byte> data, int maximumBytes = 8 * 1024 * 1024, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maximumBytes is < 1 or > NativeRtfImporter.MaximumBytes) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (data.Length < 16) throw new InvalidDataException("The compressed RTF header is incomplete.");
        var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(data); var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var type = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]); var crc = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        if (compressedSize != data.Length - 4 || rawSize > maximumBytes) throw new InvalidDataException("The compressed RTF declares an invalid or excessive size.");
        var input = data[16..];
        if (type == 0x414c454d)
        {
            if (crc != 0 || rawSize != input.Length) throw new InvalidDataException("The uncompressed RTF header is invalid.");
            return input.ToArray();
        }
        if (type != 0x75465a4c) throw new InvalidDataException("The RTF compression type is unknown.");
        if (Checksum(input, cancellationToken) != crc) throw new InvalidDataException("The compressed RTF checksum is invalid.");
        var dictionary = new byte[4096]; InitialDictionary.CopyTo(dictionary, 0);
        var write = InitialDictionary.Length; var initialized = write; var result = new byte[(int)rawSize]; var output = 0; var index = 0;
        void Emit(byte value)
        {
            if (output >= result.Length) throw new InvalidDataException("The compressed RTF expands past its declared length.");
            result[output++] = value; dictionary[write] = value; write = (write + 1) & 4095; initialized = Math.Min(4096, initialized + 1);
        }
        while (index < input.Length)
        {
            cancellationToken.ThrowIfCancellationRequested(); var control = input[index++];
            for (var bit = 0; bit < 8; bit++)
            {
                if ((control & (1 << bit)) == 0)
                {
                    if (index >= input.Length) throw new InvalidDataException("The compressed RTF is truncated.");
                    Emit(input[index++]); continue;
                }
                if (index + 1 >= input.Length) throw new InvalidDataException("The compressed RTF reference is truncated.");
                var reference = (input[index++] << 8) | input[index++]; var read = reference >> 4;
                if (read == write)
                {
                    if (output != result.Length) throw new InvalidDataException("The compressed RTF ends before its declared length.");
                    return result;
                }
                var length = (reference & 15) + 2;
                for (var count = 0; count < length; count++)
                {
                    if (read >= initialized) throw new InvalidDataException("The compressed RTF references uninitialized dictionary data.");
                    Emit(dictionary[read]); read = (read + 1) & 4095;
                }
            }
        }
        throw new InvalidDataException("The compressed RTF end marker is missing.");
    }
    private static uint Checksum(ReadOnlySpan<byte> data, CancellationToken ct)
    {
        uint crc = 0;
        for (var index = 0; index < data.Length; index++)
        {
            if ((index & 65535) == 0) ct.ThrowIfCancellationRequested();
            crc ^= data[index]; for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return crc;
    }
}
