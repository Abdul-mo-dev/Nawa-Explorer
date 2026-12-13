using System.Net;
using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Contracts;
using Nawa.Core.Media;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class MediaBoundsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchReadsHeadersFirstAndEnforcesTheLimitWhileStreaming(bool declaredLength)
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        await using var agent = new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        var content = new OversizeContent(declaredLength);
        using var client = new HttpClient(new FixtureHandler(content));
        using var service = new MediaService(agent,new SettingsService(scope.Environment,events),publicClient: client);
        var error = await Assert.ThrowsAsync<IOException>(() => service.InvokeAsync("media.search",new JsonObject { ["query"] = "flowers" }));
        Assert.Contains("size limit",error.Message,StringComparison.Ordinal);
        Assert.False(content.WasBuffered);
        if (declaredLength) Assert.Equal(0,content.Source.BytesRead);
        else Assert.InRange(content.Source.BytesRead,4 * 1024 * 1024 + 1,4 * 1024 * 1024 + 65536);
    }

    private sealed class FixtureHandler(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Assert.Equal("api.openverse.org",request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
    private sealed class OversizeContent(bool declaredLength) : HttpContent
    {
        public EndlessStream Source { get; } = new();
        public bool WasBuffered { get; private set; }
        protected override bool TryComputeLength(out long length) { length = 16 * 1024 * 1024; return declaredLength; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(Source);
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(Source);
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context) { WasBuffered = true; throw new InvalidOperationException("The full response must never be pre-buffered."); }
        protected override void Dispose(bool disposing) { if (disposing) Source.Dispose(); base.Dispose(disposing); }
    }
    private sealed class EndlessStream : Stream
    {
        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count) { Array.Fill(buffer,(byte)'x',offset,count); BytesRead += count; return count; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); buffer.Span.Fill((byte)'x'); BytesRead += buffer.Length; return ValueTask.FromResult(buffer.Length); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    }
}
