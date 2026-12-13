using System.Threading.Channels;

namespace Nawa.Presentation.Tests;

public sealed class DocumentSnapshotRaceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AwaitedMutationReloadFollowsTheSupersedingReadWithoutReplacingNewDrafts(bool typeWhileWaiting, bool failLatestRead)
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("overlapping-snapshots.txt");
        await File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path);
        var firstStarted = Signal(); var latestStarted = Signal();
        var releaseFirst = Signal(); var releaseLatest = Signal(); var reads = 0;
        fixture.Api.AfterDocumentCall = async (method, _, _) =>
        {
            if (method != "documents.read") return;
            var index = ++reads;
            if (index == 1) { firstStarted.SetResult(); await releaseFirst.Task; }
            else if (index == 2)
            {
                latestStarted.SetResult(); await releaseLatest.Task;
                if (failLatestRead) throw new InvalidOperationException("Latest snapshot could not be read.");
            }
        };

        var context = new QueuedContext();
        var mutation = context.Start(() => document.ExecuteAsync("set_content", new() { ["content"] = "accepted mutation" }));
        await context.UntilAsync(() => firstStarted.Task.IsCompleted);
        var refresh = context.Start(() => document.LoadAsync());
        await context.UntilAsync(() => latestStarted.Task.IsCompleted);
        Assert.Equal(2, reads);

        // Both read continuations are now registered on this controlled queue.
        // Resume exactly the older one while the newer response stays blocked.
        // This does not rely on a delay or scheduler timing to expose the race.
        releaseFirst.SetResult(); await context.NextAsync(); context.Drain();
        Assert.False(mutation.IsCompleted);
        Assert.False(refresh.IsCompleted);
        Assert.Equal("saved", document.Structure["content"]!.GetValue<string>());

        if (typeWhileWaiting) document.Content = "newer local draft 日本語 العربية";
        var generation = document.DraftGeneration;
        releaseLatest.SetResult();
        await context.UntilAsync(() => mutation.IsCompleted && refresh.IsCompleted);
        if (failLatestRead)
        {
            var mutationError = await Assert.ThrowsAsync<InvalidOperationException>(() => mutation);
            var refreshError = await Assert.ThrowsAsync<InvalidOperationException>(() => refresh);
            Assert.Equal("Latest snapshot could not be read.", mutationError.Message);
            Assert.Equal(mutationError.Message, refreshError.Message);
            Assert.Equal("saved", document.Structure["content"]!.GetValue<string>());
        }
        else
        {
            await Task.WhenAll(mutation, refresh);
            Assert.Equal(typeWhileWaiting ? "newer local draft 日本語 العربية" : "accepted mutation", document.Content);
            Assert.Equal(typeWhileWaiting ? "saved" : "accepted mutation", document.Structure["content"]!.GetValue<string>());
            Assert.Equal(typeWhileWaiting, document.HasLocalDraft);
            Assert.Equal(generation, document.DraftGeneration);
        }
        fixture.Api.AfterDocumentCall = null;
        Assert.Equal("saved", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task MutationAlsoWaitsForAReadStartedByTheStructurePublicationCallback()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("publication-snapshot.txt"); await File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path);
        var latestStarted = Signal(); var releaseLatest = Signal(); var reads = 0; var requested = false;
        fixture.Api.AfterDocumentCall = async (method, _, _) =>
        {
            if (method == "documents.read" && ++reads == 2) { latestStarted.SetResult(); await releaseLatest.Task; }
        };
        Task? refresh = null;
        void Published(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (requested || args.PropertyName != nameof(document.Structure)) return;
            requested = true; refresh = document.LoadAsync();
        }
        document.PropertyChanged += Published;
        var context = new QueuedContext();
        var mutation = context.Start(() => document.ExecuteAsync("set_content", new() { ["content"] = "published mutation" }));
        await context.UntilAsync(() => latestStarted.Task.IsCompleted); context.Drain();
        var latest = Assert.IsAssignableFrom<Task>(refresh); Assert.False(latest.IsCompleted); Assert.False(mutation.IsCompleted);
        releaseLatest.SetResult(); await context.UntilAsync(() => mutation.IsCompleted && latest.IsCompleted);
        await Task.WhenAll(mutation, latest);
        document.PropertyChanged -= Published; fixture.Api.AfterDocumentCall = null;
        Assert.Equal(2, reads);
        Assert.Equal("published mutation", document.Content);
        Assert.Equal("published mutation", document.Structure["content"]!.GetValue<string>());
        Assert.False(document.HasLocalDraft);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Runs one captured UI continuation at a time without sleeps or a native window.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Channel<Action> callbacks = Channel.CreateUnbounded<Action>();
        public override SynchronizationContext CreateCopy() => this;
        public override void Post(SendOrPostCallback callback, object? state) => callbacks.Writer.TryWrite(() => callback(state));
        private void Run(Action callback)
        {
            var previous = Current; SetSynchronizationContext(this);
            try { callback(); }
            finally { SetSynchronizationContext(previous); }
        }
        public Task Start(Func<Task> operation)
        {
            Task? result = null; Run(() => result = operation()); return result!;
        }
        public async Task NextAsync()
        {
            var callback = await callbacks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Run(callback);
        }
        public void Drain() { while (callbacks.Reader.TryRead(out var callback)) Run(callback); }
        public async Task UntilAsync(Func<bool> ready)
        {
            while (!ready()) await NextAsync();
        }
    }
}
