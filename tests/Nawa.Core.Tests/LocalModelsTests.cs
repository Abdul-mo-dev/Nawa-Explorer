using System.IO.Compression;
using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Models;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class LocalModelsTests
{
    private const string Revision = "0123456789abcdef0123456789abcdef01234567";
    private static readonly byte[] Gguf = [71, 71, 85, 70, 3, 0, 0, 0, 1, 2, 3, 4];

    [Fact]
    public async Task ProfilesPersistWithRevisionChecksAndSetTheFirstDefaultWithoutOverwritingIt()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        await using var models = new ModelService(scope.Environment, new AgentTestSecrets(), events);
        var settings = new SettingsService(scope.Environment, events);
        await using var local = new LocalModelsService(scope.Environment, models, settings, events);
        var profile = Profile(scope.Directory);
        var first = await local.InvokeAsync("localModels.save", Save(profile, 0));
        Assert.Equal(1, first!["revision"]!.GetValue<long>());
        Assert.Equal(profile.Id, first["defaultModelId"]!.GetValue<string>());
        var saved = Assert.Single(await models.ReadAsync());
        Assert.Equal($"http://127.0.0.1:{profile.Port}/v1", saved.BaseUrl);
        Assert.Equal(["chat", "tools"], saved.Capabilities);
        Assert.Equal(profile.ContextSize, saved.ContextWindow);
        await Assert.ThrowsAsync<InvalidOperationException>(() => local.InvokeAsync("localModels.save", Save(profile with { Name = "stale edit" }, 0)));
        await Assert.ThrowsAsync<ArgumentException>(() => local.InvokeAsync("localModels.save", Save(profile with { Id = "duplicate-port" }, 1)));
        var second = profile with { Id = "second", Name = "Second local model", Port = profile.Port + 1 };
        var result = await local.InvokeAsync("localModels.save", Save(second, 1));
        Assert.Equal(profile.Id, result!["defaultModelId"]!.GetValue<string>());
        await local.InvokeAsync("localModels.default", new() { ["id"] = second.Id });
        result = await local.InvokeAsync("localModels.delete", new() { ["id"] = second.Id, ["revision"] = 2 });
        Assert.Equal("", result!["defaultModelId"]!.GetValue<string>());
        Assert.Single(await models.ReadAsync());
    }

    [Fact]
    public void LaunchOptionsPreservePathsAndPreventConflictingManagedFlags()
    {
        var profile = Profile(Path.Combine(Path.GetTempPath(), "model path with spaces"));
        var arguments = LocalModelsService.Arguments(profile);
        Assert.Equal(profile.ModelPath, arguments[Array.IndexOf(arguments, "--model") + 1]);
        Assert.Equal("127.0.0.1", arguments[Array.IndexOf(arguments, "--host") + 1]);
        Assert.Contains("--jinja", arguments);
        Assert.DoesNotContain("--embedding", arguments);
        var embedding = LocalModelsService.Arguments(profile with { Kind = "embedding", Pooling = "mean", GpuLayers = "0" });
        Assert.Contains("--embedding", embedding); Assert.DoesNotContain("--jinja", embedding);
        Assert.Equal("mean", embedding[Array.IndexOf(embedding, "--pooling") + 1]);
        foreach (var forbidden in new[] { "--host=0.0.0.0", "--port", "--model", "-m", "--embedding", "--parallel=9" })
            Assert.Throws<ArgumentException>(() => LocalModelsService.Validate(profile with { ExtraArguments = [forbidden] }));
        Assert.Throws<ArgumentException>(() => LocalModelsService.Validate(profile with { Port = 80 }));
    }

    [Fact]
    public async Task AutostartReportsMissingModelAndCanBeDisposedCleanly()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        await using var models = new ModelService(scope.Environment, new AgentTestSecrets(), events);
        await using var local = new LocalModelsService(scope.Environment, models, new(scope.Environment, events), events);
        await local.InvokeAsync("localModels.save", Save(Profile(scope.Directory) with { AutoStart = true }, 0));
        local.BeginAutomaticStartup();
        JsonObject state = new();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        do
        {
            state = await local.InspectAsync(timeout.Token);
            if (state["profiles"]![0]!["state"]!.GetValue<string>() == "failed") break;
            await Task.Delay(10, timeout.Token);
        } while (true);
        Assert.NotEmpty(state["profiles"]![0]!["error"]!.GetValue<string>());
        Assert.False((await models.ListAsync())[0]!["running"]!.GetValue<bool>());
    }

    [Fact]
    public async Task GgufHeaderIsCheckedBeforeAnyServerLaunch()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory, "model.gguf");
        await File.WriteAllBytesAsync(path, Gguf);
        await LocalModelsService.ValidateGgufAsync(path);
        await File.WriteAllTextAsync(path, "an HTML error page instead of a model");
        await Assert.ThrowsAsync<InvalidDataException>(() => LocalModelsService.ValidateGgufAsync(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelDownloadsInstallOnlyVerifiedBytesAndCleanPartialFiles(bool corrupt)
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        var body = Gguf.ToArray(); if (corrupt) body[^1] ^= 0xff;
        using var transport = new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.StartsWith("/api/models/", StringComparison.Ordinal)
            ? Json(Catalog(Gguf)) : Bytes(body)));
        await using var downloads = new LocalModelDownloads(scope.Environment, events, transport);
        var file = Assert.Single(await downloads.FilesAsync("owner/model"));
        Assert.Equal(Revision, file.Revision);
        var done = Completion(events); downloads.DownloadModel(file.Repository, file.Revision, file.Name);
        await done;
        Assert.Equal(corrupt ? "failed" : "completed", downloads.Progress.State);
        var target = downloads.ModelDestination(file.Repository, file.Name);
        Assert.Equal(!corrupt, File.Exists(target));
        if (!corrupt) { Assert.Equal(Gguf, await File.ReadAllBytesAsync(target)); Assert.True(File.Exists(target + ".source.json")); }
        Assert.Empty(Directory.EnumerateFiles(downloads.DirectoryPath, "*.partial*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancelledDownloadsNeverBecomeInstalledModels()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var transport = new FakeHttp(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/models/", StringComparison.Ordinal)) return Json(Catalog(Gguf));
            requested.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return Bytes(Gguf);
        });
        await using var downloads = new LocalModelDownloads(scope.Environment, events, transport);
        var file = Assert.Single(await downloads.FilesAsync("owner/model"));
        var done = Completion(events); downloads.DownloadModel(file.Repository, file.Revision, file.Name);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5)); downloads.Cancel(); await done;
        Assert.Equal("cancelled", downloads.Progress.State); Assert.Empty(downloads.InstalledModels());
    }

    [Fact]
    public async Task BinaryInstallerKeepsRuntimeLibrariesAndVerifiesThePackage()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        var executable = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var archive = Zip(("bin/" + executable, "fixture executable", 0), ("bin/runtime-library.dat", "required sibling", 0));
        var release = new JsonArray(new JsonObject
        {
            ["tag_name"] = "b-test", ["draft"] = false, ["assets"] = new JsonArray(new JsonObject
            {
                ["id"] = 42, ["name"] = "llama-test.zip", ["size"] = archive.Length,
                ["digest"] = "sha256:" + Hash(archive), ["browser_download_url"] = "https://github.com/ggml-org/llama.cpp/releases/download/b-test/llama-test.zip"
            })
        });
        using var transport = new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.Host == "api.github.com" ? Json(release) : Bytes(archive)));
        await using var downloads = new LocalModelDownloads(scope.Environment, events, transport);
        Assert.Single(await downloads.ReleasesAsync());
        var done = Completion(events); downloads.InstallBinary(42); await done;
        Assert.Equal("completed", downloads.Progress.State);
        var installed = Assert.Single(downloads.InstalledBinaries());
        Assert.Equal("required sibling", await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(installed)!, "runtime-library.dat")));
        downloads.RemoveBinary(installed); Assert.Empty(downloads.InstalledBinaries());
    }

    [Theory]
    [InlineData("../escape", 0)]
    [InlineData("/absolute", 0)]
    [InlineData("folder/../../escape", 0)]
    [InlineData("link", 0xa000)]
    public async Task BinaryExtractionRejectsTraversalAndLinks(string name, int type)
    {
        using var scope = new AgentTestScope(); var archive = Path.Combine(scope.Directory, "bad.zip");
        await File.WriteAllBytesAsync(archive, Zip((name, "outside", type)));
        await Assert.ThrowsAsync<InvalidDataException>(() => LocalModelDownloads.ExtractAsync(archive, Path.Combine(scope.Directory, "extract"), true));
    }

    [Theory]
    [InlineData("libmodel.so.1", true)]
    [InlineData("../../outside", false)]
    public async Task UnixLibraryLinksAreMaterializedOnlyWithinVerifiedPackage(string linkTarget, bool allowed)
    {
        using var scope = new AgentTestScope(); var archive = Path.Combine(scope.Directory, "runtime.tar.gz");
        await using (var file = File.Create(archive))
        await using (var gzip = new GZipStream(file, CompressionMode.Compress))
        await using (var writer = new TarWriter(gzip, leaveOpen: true))
        {
            using var bytes = new MemoryStream("verified library bytes"u8.ToArray());
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "bin/libmodel.so.1") { DataStream = bytes });
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "bin/libmodel.so") { LinkName = linkTarget });
        }
        var target = Path.Combine(scope.Directory, "extract");
        if (!allowed) { await Assert.ThrowsAsync<InvalidDataException>(() => LocalModelDownloads.ExtractAsync(archive, target, false)); return; }
        await LocalModelDownloads.ExtractAsync(archive, target, false);
        var library = Path.Combine(target, "bin", "libmodel.so");
        Assert.Equal("verified library bytes", await File.ReadAllTextAsync(library));
        Assert.Null(new FileInfo(library).LinkTarget);
    }

    private static LocalModelProfile Profile(string directory) => new()
    {
        Id = "nemotron", Name = RecommendedLocalModel.Name, Alias = RecommendedLocalModel.Alias,
        ModelPath = Path.Combine(directory, "model.gguf"), ExecutablePath = Path.Combine(directory, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server")
    };
    private static JsonObject Save(LocalModelProfile profile, long revision) => new() { ["revision"] = revision, ["profile"] = JsonSerializer.SerializeToNode(profile, JsonValues.Options) };
    private static JsonObject Catalog(byte[] bytes) => new()
    {
        ["sha"] = Revision, ["siblings"] = new JsonArray(new JsonObject { ["rfilename"] = "model.gguf", ["lfs"] = new JsonObject { ["size"] = bytes.Length, ["sha256"] = Hash(bytes) } })
    };
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static HttpResponseMessage Json(JsonNode value) => new(HttpStatusCode.OK) { Content = new StringContent(value.ToJsonString(), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Bytes(byte[] value) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(value) };
    private static byte[] Zip(params (string Name, string Text, int Type)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.Name); entry.ExternalAttributes = file.Type << 16;
                using var writer = new StreamWriter(entry.Open()); writer.Write(file.Text);
            }
        return stream.ToArray();
    }
    private static async Task Completion(NawaEventBus events)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(NawaEvent e) { if (e.Type == "localModels.changed" && e.Data?["state"]?.GetValue<string>() is "completed" or "failed" or "cancelled") complete.TrySetResult(); }
        events.Published += Changed;
        try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { events.Published -= Changed; }
    }
    private sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => response(request, ct);
    }
}
