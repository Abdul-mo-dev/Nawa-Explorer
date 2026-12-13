namespace Nawa.Core.Workspace;

/// <summary>
/// Native filesystem transfers. Copies are prepared beside the destination and
/// published without overwrite only after the complete source has been read.
/// Recursive walks reject links, enforce resource bounds and honor cancellation.
/// </summary>
internal static class WorkspaceFileTransfer
{
    internal sealed record Limits(int MaximumEntries = 100_000, int MaximumDepth = 128, long MaximumBytes = 50L * 1024 * 1024 * 1024);
    internal sealed record Progress(string Destination, int CompletedEntries, int TotalEntries, long CopiedBytes, long TotalBytes);
    private sealed record Entry(string RelativePath, bool IsDirectory, long Length, DateTime Modified, DateTime Created);
    private sealed record Snapshot(bool IsDirectory, IReadOnlyList<Entry> Entries, long Bytes);
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool IsWithin(string path, string directory)
    {
        path = Path.TrimEndingDirectorySeparator(WorkspaceService.CanonicalPath(path));
        directory = Path.TrimEndingDirectorySeparator(WorkspaceService.CanonicalPath(directory));
        return PathComparer.Equals(path, directory) || path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar, PathComparison);
    }

    internal static async Task<string> TransferAsync(string sourcePath, string destinationDirectory, bool move,
        CancellationToken ct = default, Limits? limits = null, Action<Progress>? progress = null)
    {
        limits ??= new();
        if (limits.MaximumEntries < 1 || limits.MaximumDepth < 0 || limits.MaximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(limits));
        ct.ThrowIfCancellationRequested();
        var source = Path.TrimEndingDirectorySeparator(WorkspaceService.CanonicalPath(sourcePath));
        var directory = Path.TrimEndingDirectorySeparator(WorkspaceService.CanonicalPath(destinationDirectory));
        if (PathComparer.Equals(source, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(source)!)))
            throw new IOException("A filesystem root cannot be copied or moved.");
        EnsureNoLinkAncestors(source);
        EnsureNoLinkAncestors(directory);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        var destination = Path.Combine(directory, Path.GetFileName(source));
        if (IsWithin(directory, source) || PathComparer.Equals(source, destination))
            throw new IOException("Choose a different destination outside the source folder.");
        if (Exists(destination)) throw new IOException("An item with the same name already exists in the destination folder.");

        var snapshot = await Task.Run(() => Inspect(source, limits, ct), ct).ConfigureAwait(false);
        progress?.Invoke(new(destination, 0, snapshot.Entries.Count, 0, snapshot.Bytes));
        ct.ThrowIfCancellationRequested();

        // Directory.Move is an atomic rename on one volume and refuses an
        // occupied target. A cross-volume move falls back to the staged copy.
        if (move && snapshot.IsDirectory)
        {
            try
            {
                EnsureNoLinkAncestors(directory);
                Directory.Move(source, destination);
                progress?.Invoke(new(destination, snapshot.Entries.Count, snapshot.Entries.Count, snapshot.Bytes, snapshot.Bytes));
                return destination;
            }
            catch (IOException) when (!Exists(destination) && Directory.Exists(source)) { }
        }

        var staging = Path.Combine(directory, ".nawa-transfer-" + Guid.NewGuid().ToString("N") + ".partial");
        var ownsStaging = false;
        var published = false;
        try
        {
            if (Exists(staging)) throw new IOException("A temporary transfer location is already occupied.");
            if (snapshot.IsDirectory) { Directory.CreateDirectory(staging); ownsStaging = true; }
            long copied = 0;
            var completed = 0;
            var buffer = new byte[128 * 1024];
            foreach (var item in snapshot.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var from = item.RelativePath.Length == 0 ? source : Path.Combine(source, item.RelativePath);
                var to = item.RelativePath.Length == 0 ? staging : Path.Combine(staging, item.RelativePath);
                EnsureNoLinkAncestors(from);
                if (item.IsDirectory)
                {
                    Directory.CreateDirectory(to);
                    completed++;
                    continue;
                }
                VerifyFile(from, item);
                await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    ownsStaging = true;
                    long fileBytes = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
                    {
                        fileBytes += read;
                        copied += read;
                        if (fileBytes > item.Length || copied > limits.MaximumBytes) throw new IOException("The source changed or exceeded the transfer size limit.");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    if (fileBytes != item.Length) throw new IOException("The source changed while it was being copied.");
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
                VerifyFile(from, item);
                File.SetLastWriteTimeUtc(to, item.Modified);
                completed++;
                progress?.Invoke(new(destination, completed, snapshot.Entries.Count, copied, snapshot.Bytes));
            }
            foreach (var item in snapshot.Entries.Where(x => x.IsDirectory).Reverse())
                Directory.SetLastWriteTimeUtc(item.RelativePath.Length == 0 ? staging : Path.Combine(staging, item.RelativePath), item.Modified);
            var after = await Task.Run(() => Inspect(source, limits, ct), ct).ConfigureAwait(false);
            VerifySnapshot(snapshot, after);
            ct.ThrowIfCancellationRequested();
            EnsureNoLinkAncestors(directory);
            if (snapshot.IsDirectory) Directory.Move(staging, destination); else File.Move(staging, destination, overwrite: false);
            published = true;

            // Publication is the commit point. Cancellation must not leave a
            // successful move looking cancelled halfway through source removal.
            if (move)
            {
                try
                {
                    VerifySnapshot(snapshot, Inspect(source, limits, CancellationToken.None));
                    if (snapshot.IsDirectory) Directory.Delete(source, recursive: true); else File.Delete(source);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"The complete copy is available at '{destination}', but the original could not be fully removed. Review both locations before trying the move again.", error);
                }
            }
            return destination;
        }
        finally
        {
            if (ownsStaging && !published)
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); else File.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static Snapshot Inspect(string root, Limits limits, CancellationToken ct)
    {
        EnsureNoLinkAncestors(root);
        var rootAttributes = File.GetAttributes(root);
        var directory = rootAttributes.HasFlag(FileAttributes.Directory);
        var entries = new List<Entry>();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        long bytes = 0;
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (path, depth) = pending.Pop();
            if (depth > limits.MaximumDepth) throw new IOException("This folder exceeds the transfer depth limit.");
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Symbolic links and reparse points cannot be copied or moved recursively.");
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            info.Refresh();
            var length = info is FileInfo file ? file.Length : 0;
            bytes = checked(bytes + length);
            if (bytes > limits.MaximumBytes) throw new IOException("This selection exceeds the transfer size limit.");
            if (entries.Count >= limits.MaximumEntries) throw new IOException("This selection contains too many items for one transfer.");
            entries.Add(new(PathComparer.Equals(path, root) ? "" : Path.GetRelativePath(root, path), isDirectory, length, info.LastWriteTimeUtc, info.CreationTimeUtc));
            if (!isDirectory) continue;
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
            {
                ct.ThrowIfCancellationRequested();
                if (entries.Count + pending.Count >= limits.MaximumEntries) throw new IOException("This selection contains too many items for one transfer.");
                pending.Push((child, depth + 1));
            }
        }
        return new(directory, entries, bytes);
    }

    private static void VerifySnapshot(Snapshot original, Snapshot current)
    {
        if (original.IsDirectory != current.IsDirectory || original.Bytes != current.Bytes || original.Entries.Count != current.Entries.Count)
            throw new IOException("The source changed while it was being copied. No original files were removed.");
        var expected = original.Entries.ToDictionary(x => x.RelativePath, PathComparer);
        foreach (var entry in current.Entries)
            if (!expected.TryGetValue(entry.RelativePath, out var before) || before != entry)
                throw new IOException("The source changed while it was being copied. No original files were removed.");
    }

    private static void VerifyFile(string path, Entry expected)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length != expected.Length || info.LastWriteTimeUtc != expected.Modified || info.CreationTimeUtc != expected.Created)
            throw new IOException("The source changed while it was being copied.");
    }

    private static void EnsureNoLinkAncestors(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Symbolic links and reparse points cannot be used as transfer locations.");
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
