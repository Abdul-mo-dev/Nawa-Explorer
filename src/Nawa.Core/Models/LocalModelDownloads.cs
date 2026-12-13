using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;

namespace Nawa.Core.Models;

/// <summary>User-operated model/binary acquisition. Never exposed as an agent tool.</summary>
public sealed class LocalModelDownloads : IAsyncDisposable
{
    private const long MaximumModelBytes = 128L * 1024 * 1024 * 1024;
    private readonly string root;
    private readonly HttpClient client;
    private readonly NawaEventBus events;
    private readonly ConcurrentDictionary<long, LocalBinaryAsset> assets = new();
    private readonly ConcurrentDictionary<string, RemoteGgufFile> catalog = new();
    private readonly object jobGate = new();
    private CancellationTokenSource? cancellation;
    private Task? job;
    private LocalDownloadProgress progress = new();
    private bool disposed;
    public string DirectoryPath => root;
    public LocalDownloadProgress Progress { get { lock (jobGate) return progress; } }

    public LocalModelDownloads(NawaEnvironment environment, NawaEventBus events, HttpMessageHandler? handler = null)
    {
        root = Path.Combine(environment.DataDirectory, "local-models");
        this.events = events;
        client = new(handler ?? CreateTransport()) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Nawa-Explorer/1.0");
    }

    private static SocketsHttpHandler CreateTransport() => new()
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(25),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            if (addresses.Length == 0 || addresses.Any(IsPrivate)) throw new HttpRequestException("Downloads require a public HTTPS destination.");
            Exception? error = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct); return new NetworkStream(socket, ownsSocket: true); }
                catch (Exception ex) when (ex is SocketException or IOException) { socket.Dispose(); error = ex; }
                catch { socket.Dispose(); throw; }
            }
            throw new HttpRequestException("Could not connect to the download host.", error);
        }
    };
    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal) return true;
        var b = address.GetAddressBytes();
        return b.Length == 4 ? b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127 : (b[0] & 0xfe) == 0xfc;
    }
    private static void ValidateHttps(Uri uri)
    {
        if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length > 0 || uri.IsLoopback ||
            uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(uri.Host, out var address) && IsPrivate(address))
            throw new InvalidDataException("Downloads require public HTTPS URLs without embedded credentials.");
    }
    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken ct)
    {
        for (var redirects = 0; redirects < 8; redirects++)
        {
            ValidateHttps(uri);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var next = response.Headers.Location; response.Dispose();
                if (next is null) throw new HttpRequestException("Download redirect has no destination.");
                uri = next.IsAbsoluteUri ? next : new Uri(uri, next); continue;
            }
            if (!response.IsSuccessStatusCode) { var status = (int)response.StatusCode; response.Dispose(); throw new HttpRequestException($"Download service returned HTTP {status}."); }
            return response;
        }
        throw new HttpRequestException("Too many download redirects.");
    }
    private async Task<JsonNode> JsonAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var response = await GetAsync(new Uri(url), timeout.Token);
        if (response.Content.Headers.ContentLength is > 8 * 1024 * 1024) throw new InvalidDataException("Catalog response is too large.");
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream(); var buffer = new byte[32768]; int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
        { if (output.Length + count > 8 * 1024 * 1024) throw new InvalidDataException("Catalog response is too large."); output.Write(buffer, 0, count); }
        return JsonNode.Parse(output.ToArray()) ?? throw new InvalidDataException("Empty catalog response.");
    }
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static string Repository(string value)
    {
        if (!Regex.IsMatch(value, @"^[a-zA-Z0-9_.-]+/[a-zA-Z0-9_.-]+$", RegexOptions.CultureInvariant) || value.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Use a Hugging Face owner/repository identifier.");
        return value;
    }
    public async Task<string[]> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 160) throw new ArgumentException("Enter a model search query up to 160 characters.");
        var result = await JsonAsync("https://huggingface.co/api/models?filter=gguf&limit=25&search=" + Uri.EscapeDataString(query.Trim()), ct) as JsonArray ?? throw new InvalidDataException("Invalid model search response.");
        return result.OfType<JsonObject>().Select(x => x.ReadText("id")).Where(x => Regex.IsMatch(x, @"^[a-zA-Z0-9_.-]+/[a-zA-Z0-9_.-]+$") && !x.Contains("..", StringComparison.Ordinal)).ToArray();
    }
    public async Task<RemoteGgufFile[]> FilesAsync(string repository, CancellationToken ct = default)
    {
        repository = Repository(repository);
        var value = await JsonAsync($"https://huggingface.co/api/models/{repository}?blobs=true", ct);
        var revision = value["sha"]?.GetValue<string>() ?? "";
        if (revision.Length != 40 || !revision.All(Uri.IsHexDigit) || value["siblings"] is not JsonArray files) throw new InvalidDataException("Invalid model file catalog.");
        var result = new List<RemoteGgufFile>();
        foreach (var file in files.OfType<JsonObject>())
        {
            var name = file.ReadText("rfilename"); var lfs = file["lfs"] as JsonObject;
            if (!name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || lfs is null || !Hash(lfs.ReadText("sha256"))) continue;
            SafeChild(Path.Combine(root, "models"), name);
            var size = lfs["size"]?.GetValue<long>() ?? 0;
            if (size is < 8 or > MaximumModelBytes) continue;
            var entry = new RemoteGgufFile(repository, revision, name, size, lfs.ReadText("sha256").ToLowerInvariant());
            result.Add(entry); catalog[repository + "|" + revision + "|" + name] = entry;
        }
        return result.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }
    public async Task<LocalBinaryAsset[]> ReleasesAsync(CancellationToken ct = default)
    {
        var value = await JsonAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10", ct) as JsonArray ?? throw new InvalidDataException("Invalid llama.cpp release catalog.");
        foreach (var release in value.OfType<JsonObject>().Where(x => !x.ReadFlag("draft")))
        {
            var result = new List<LocalBinaryAsset>(); var tag = release.ReadText("tag_name");
            foreach (var row in (release["assets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var name = row.ReadText("name"); var digest = row.ReadText("digest"); var url = row.ReadText("browser_download_url");
                if (!name.StartsWith("llama-", StringComparison.Ordinal) || !(name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !Hash(digest[7..]) || !url.StartsWith("https://github.com/ggml-org/llama.cpp/releases/download/", StringComparison.Ordinal)) continue;
                var id = row["id"]?.GetValue<long>() ?? 0; var bytes = row["size"]?.GetValue<long>() ?? 0;
                if (id <= 0 || bytes is < 8 or > 4L * 1024 * 1024 * 1024) continue;
                var asset = new LocalBinaryAsset(id, tag, name, bytes, digest[7..].ToLowerInvariant(), url); result.Add(asset); assets[id] = asset;
            }
            if (result.Count > 0)
            {
                var platform = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "macos" : "ubuntu";
                var architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
                return result.OrderBy(x => x.Name.Contains(platform, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Name.Contains(architecture, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
            }
        }
        throw new InvalidDataException("No llama.cpp binary archives with published SHA-256 metadata were found.");
    }
    public LocalDownloadProgress DownloadModel(string repository, string revision, string name)
    {
        if (!catalog.TryGetValue(repository + "|" + revision + "|" + name, out var file)) throw new InvalidOperationException("Refresh the repository file catalog before downloading.");
        var target = ModelDestination(file.Repository, file.Name);
        return StartJob(file.Name, file.Bytes, async ct =>
        {
            if (File.Exists(target)) throw new IOException("This model is already installed. Remove it through model management before downloading again.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".partial";
            var receipt = temporary + ".source.json";
            try
            {
                var filePath = string.Join("/", file.Name.Split('/').Select(Uri.EscapeDataString));
                await TransferAsync($"https://huggingface.co/{file.Repository}/resolve/{file.Revision}/{filePath}", temporary, file.Bytes, file.Sha256, ct);
                await LocalModelsService.ValidateGgufAsync(temporary, false, ct);
                await File.WriteAllTextAsync(receipt, JsonValues.Node(file)!.ToJsonString(JsonValues.Options), ct);
                ct.ThrowIfCancellationRequested(); File.Move(temporary, target, false);
                try { File.Move(receipt, target + ".source.json", false); }
                catch { File.Delete(target); throw; }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); if (File.Exists(receipt)) File.Delete(receipt); }
        });
    }
    public string ModelDestination(string repository, string name) => SafeChild(Path.Combine(root, "models", Repository(repository).Replace('/', '_')), name);
    public LocalDownloadProgress InstallBinary(long id)
    {
        if (!assets.TryGetValue(id, out var asset)) throw new InvalidOperationException("Refresh the binary release list before installing.");
        return StartJob(asset.Name, asset.Bytes, async ct =>
        {
            var directory = Path.Combine(root, "binaries"); Directory.CreateDirectory(directory);
            var target = SafeChild(directory, asset.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (Directory.Exists(target)) throw new IOException("This binary package is already installed.");
            var stage = target + "." + Guid.NewGuid().ToString("N") + ".partial"; Directory.CreateDirectory(stage);
            var archive = stage + ".download";
            try
            {
                await TransferAsync(asset.Url, archive, asset.Bytes, asset.Sha256, ct);
                await ExtractAsync(archive, stage, asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), ct);
                var executables = Directory.EnumerateFiles(stage, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server", SearchOption.AllDirectories).ToArray();
                if (executables.Length == 0) throw new InvalidDataException("The selected archive does not contain a llama-server executable for this operating system. Choose a complete matching binary package.");
                if (!OperatingSystem.IsWindows()) foreach (var executable in executables) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                await File.WriteAllTextAsync(Path.Combine(stage, "nawa-binary-source.json"), JsonValues.Node(asset)!.ToJsonString(JsonValues.Options), ct);
                ct.ThrowIfCancellationRequested(); Directory.Move(stage, target);
            }
            finally { if (File.Exists(archive)) File.Delete(archive); if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        });
    }
    private LocalDownloadProgress StartJob(string name, long total, Func<CancellationToken, Task> work)
    {
        lock (jobGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (job is { IsCompleted: false }) throw new InvalidOperationException("Wait for the current download or cancel it first.");
            cancellation?.Dispose(); cancellation = new();
            var token = cancellation.Token; progress = new("downloading", name, 0, total);
            job = Task.Run(async () =>
            {
                try { await work(token); Update(x => x with { State = "completed", Received = x.Total }); }
                catch (OperationCanceledException) { Update(x => x with { State = "cancelled", Error = null }); }
                catch (Exception ex) { Update(x => x with { State = "failed", Error = JsonValues.Truncate(ex.Message, 1500) }); }
            }, CancellationToken.None);
            Publish(); return progress;
        }
    }
    private void Update(Func<LocalDownloadProgress, LocalDownloadProgress> change) { lock (jobGate) progress = change(progress); Publish(); }
    private void Publish() => events.Publish("localModels.changed", JsonValues.Node(Progress));
    private async Task TransferAsync(string url, string destination, long expectedBytes, string expectedHash, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromHours(24));
        using var response = await GetAsync(new Uri(url), deadline.Token);
        if (response.Content.Headers.ContentLength is { } length && length != expectedBytes) throw new InvalidDataException("The download size differs from the published catalog.");
        await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072]; long size = 0; var last = Environment.TickCount64;
        while (true)
        {
            var count = await input.ReadAsync(buffer, deadline.Token); if (count == 0) break;
            size += count; if (size > expectedBytes) throw new InvalidDataException("The download exceeds its published size.");
            digest.AppendData(buffer, 0, count); await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
            if (Environment.TickCount64 - last >= 250) { var current = size; Update(x => x with { Received = current }); last = Environment.TickCount64; }
        }
        await output.FlushAsync(deadline.Token);
        if (size != expectedBytes || !Convert.ToHexString(digest.GetHashAndReset()).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 or size verification failed. The download was not installed.");
    }
    public static string SafeChild(string directory, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.Contains(':') || relative.StartsWith('/') || relative.Split('/').Any(x => x is "." or ".." || x.Length == 0)) throw new InvalidDataException("Unsafe archive or model path.");
        var root = Path.GetFullPath(directory); var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException("Path escapes its managed directory.");
        return path;
    }
    public static async Task ExtractAsync(string archive, string target, bool zip, CancellationToken ct = default)
    {
        long expanded = 0; var entries = 0;
        void Budget(long bytes) { if (++entries > 20000 || bytes < 0 || (expanded += bytes) > 8L * 1024 * 1024 * 1024) throw new InvalidDataException("Binary archive exceeds its extraction limit."); }
        if (zip)
        {
            using var package = ZipFile.OpenRead(archive);
            foreach (var entry in package.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = entry.FullName.TrimEnd('/'); if (name.Length == 0) continue;
                var path = SafeChild(target, name); var type = (entry.ExternalAttributes >> 16) & 0xf000;
                if (type is not (0 or 0x8000 or 0x4000)) throw new InvalidDataException("Archive links and special files are not allowed.");
                Budget(entry.Length);
                if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var input = entry.Open(); await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await input.CopyToAsync(output, ct);
                if (output.Length != entry.Length) throw new InvalidDataException("Archive entry length mismatch.");
            }
        }
        else
        {
            var links = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var extractionRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)) + Path.DirectorySeparatorChar;
            await using var file = File.OpenRead(archive); await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (await tar.GetNextEntryAsync(false, ct) is { } entry)
            {
                var name = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
                name = name.TrimEnd('/'); if (name.Length == 0) continue;
                var path = SafeChild(target, name); Budget(entry.Length);
                if (entry.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(path); continue; }
                if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                {
                    if (string.IsNullOrWhiteSpace(entry.LinkName) || Path.IsPathRooted(entry.LinkName) || entry.LinkName.Contains('\\') || entry.LinkName.Contains(':')) throw new InvalidDataException("Unsafe binary archive link.");
                    var source = Path.GetFullPath(Path.Combine(entry.EntryType == TarEntryType.HardLink ? target : Path.GetDirectoryName(path)!, entry.LinkName));
                    if (!source.StartsWith(extractionRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || File.Exists(path) || !links.TryAdd(path, source)) throw new InvalidDataException("Binary archive link escapes or duplicates an entry.");
                    continue;
                }
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) throw new InvalidDataException("Special archive entries are not allowed.");
                if (links.ContainsKey(path)) throw new InvalidDataException("Duplicate binary archive entry.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                if (entry.DataStream is { } input) await input.CopyToAsync(output, ct);
                if (output.Length != entry.Length) throw new InvalidDataException("Archive entry length mismatch.");
            }
            // Official Unix packages use library symlinks. Materialize their verified
            // in-archive bytes after extraction, without creating a filesystem link.
            foreach (var (destination, source) in links)
            {
                ct.ThrowIfCancellationRequested();
                var resolved = source; var visited = new HashSet<string>(links.Comparer) { destination };
                while (links.TryGetValue(resolved, out var next))
                {
                    if (!visited.Add(resolved) || visited.Count > 64) throw new InvalidDataException("Cyclic binary archive link.");
                    resolved = next;
                }
                if (!File.Exists(resolved) || Directory.Exists(resolved)) throw new InvalidDataException("Binary archive link does not reference an included file.");
                Budget(new FileInfo(resolved).Length);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(resolved, destination, false);
            }
        }
    }
    public LocalModelFile[] InstalledModels()
    {
        var directory = Path.Combine(root, "models"); if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, "*.gguf", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Select(path => new FileInfo(path)).Select(x => new LocalModelFile(x.FullName, x.Name, x.Length)).OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }
    public string[] InstalledBinaries()
    {
        var directory = Path.Combine(root, "binaries"); if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Order(StringComparer.Ordinal).ToArray();
    }
    public void RemoveModel(string path)
    {
        var directory = Path.GetFullPath(Path.Combine(root, "models")) + Path.DirectorySeparatorChar;
        path = Path.GetFullPath(path);
        if (!InstalledModels().Any(x => string.Equals(x.Path, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) || !path.StartsWith(directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new UnauthorizedAccessException("Only models in Nawa's managed download directory can be removed.");
        if (Progress.State == "downloading") throw new InvalidOperationException("Finish or cancel the current download first.");
        File.Delete(path); if (File.Exists(path + ".source.json")) File.Delete(path + ".source.json");
    }
    public void RemoveBinary(string path)
    {
        path = Path.GetFullPath(path);
        if (!InstalledBinaries().Any(x => string.Equals(x, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) throw new UnauthorizedAccessException("Only managed binary packages can be removed.");
        if (Progress.State == "downloading") throw new InvalidOperationException("Finish or cancel the current download first.");
        var binaries = Path.GetFullPath(Path.Combine(root, "binaries"));
        var relative = Path.GetRelativePath(binaries, path).Split(Path.DirectorySeparatorChar);
        var package = SafeChild(binaries, relative[0]);
        if (!File.Exists(Path.Combine(package, "nawa-binary-source.json"))) throw new InvalidDataException("The binary package receipt is missing.");
        Directory.Delete(package, true);
    }
    public void Cancel() { lock (jobGate) cancellation?.Cancel(); }
    public async ValueTask DisposeAsync()
    {
        Task? pending; lock (jobGate) { disposed = true; cancellation?.Cancel(); pending = job; }
        if (pending is not null) await pending;
        cancellation?.Dispose(); client.Dispose();
    }
}
