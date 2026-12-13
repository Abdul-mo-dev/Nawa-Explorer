using Nawa.Core.Infrastructure;

namespace Nawa.Tests;

public sealed class ProtocolBoundsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task PreservesCrLfCrLfEmptyLinesAndUnterminatedLastLine(int chunkSize)
    {
        using var source = new ChunkedReader("one\r\ntwo\rthree\n\nlast",chunkSize);
        var reader = new BoundedLineReader(source,20);
        var lines = new List<string>(); while (await reader.ReadLineAsync(CancellationToken.None) is { } line) lines.Add(line);
        Assert.Equal(new[] { "one","two","three","","last" },lines);
    }

    [Fact]
    public async Task StopsAnUnterminatedProtocolLineWithoutReadingTheWholeBody()
    {
        using var source = new EndlessReader(); var reader = new BoundedLineReader(source,8192);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await reader.ReadLineAsync(CancellationToken.None));
        Assert.InRange(source.CharactersRead,8193,8192 + 4096);
    }

    [Fact]
    public async Task AcceptsExactLimitAndHonorsCancellationBeforeUsingBufferedData()
    {
        var reader = new BoundedLineReader(new StringReader("12345\r\nnext"),5);
        Assert.Equal("12345",await reader.ReadLineAsync(CancellationToken.None));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadLineAsync(cancellation.Token));
        Assert.Equal("next",await reader.ReadLineAsync(CancellationToken.None));
        Assert.Null(await reader.ReadLineAsync(CancellationToken.None));
    }

    private sealed class ChunkedReader(string text,int chunkSize) : StringReader(text)
    {
        public override ValueTask<int> ReadAsync(Memory<char> buffer,CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length,chunkSize)],cancellationToken);
    }
    private sealed class EndlessReader : TextReader
    {
        public int CharactersRead { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<char> buffer,CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); buffer.Span.Fill('x'); CharactersRead += buffer.Length; return ValueTask.FromResult(buffer.Length); }
    }
}
