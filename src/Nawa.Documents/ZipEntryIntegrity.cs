namespace Nawa.Documents;

/// <summary>Streaming ZIP CRC-32, independent of archive metadata and file-format parsers.</summary>
internal static class ZipEntryIntegrity
{
    private static readonly uint[] Table = CreateTable();
    internal static uint Update(uint state,ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes) state = Table[(state ^ value) & 0xff] ^ (state >> 8);
        return state;
    }
    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint value = 0; value < table.Length; value++)
        {
            var crc = value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320U);
            table[value] = crc;
        }
        return table;
    }
}
