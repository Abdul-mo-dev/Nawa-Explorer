using System.Runtime.CompilerServices;
using System.Text;

[assembly: InternalsVisibleTo("Nawa.Core.Tests")]

namespace Nawa.Core.Infrastructure;

/// <summary>Reads protocol lines without allowing an unterminated line to grow without a bound.</summary>
internal sealed class BoundedLineReader
{
    private readonly TextReader reader;
    private readonly int limit;
    private readonly char[] buffer;
    private int offset;
    private int count;
    private bool skipLineFeed;

    public BoundedLineReader(TextReader reader,int maximumCharacters)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (maximumCharacters is < 1 or > 16_777_216) throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        this.reader = reader; limit = maximumCharacters; buffer = new char[Math.Min(4096,maximumCharacters + 1)];
    }

    public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
    {
        StringBuilder? line = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (offset == count)
            {
                count = await reader.ReadAsync(buffer.AsMemory(),ct); offset = 0;
                if (count == 0) return line?.ToString();
            }
            if (skipLineFeed)
            {
                skipLineFeed = false;
                if (buffer[offset] == '\n') { offset++; if (offset == count) continue; }
            }
            var start = offset;
            while (offset < count && buffer[offset] is not ('\r' or '\n')) offset++;
            var length = offset - start;
            if ((line?.Length ?? 0) + length > limit) throw new InvalidDataException("The protocol line exceeds its size limit.");
            line ??= new StringBuilder(Math.Min(limit,Math.Max(128,length)));
            line.Append(buffer.AsSpan(start,length));
            if (offset == count) continue;
            skipLineFeed = buffer[offset++] == '\r';
            return line.ToString();
        }
    }
}
