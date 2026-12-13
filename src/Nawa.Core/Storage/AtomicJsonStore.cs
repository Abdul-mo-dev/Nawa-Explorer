using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Core.Storage;

public sealed class AtomicJsonStore(string filePath, Func<JsonObject>? defaults = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    public async Task<JsonObject> ReadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try { return await ReadUnlockedAsync(ct); }
        finally { gate.Release(); }
    }
    public async Task<JsonObject> UpdateAsync(Func<JsonObject, JsonObject> change, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var value = change(await ReadUnlockedAsync(ct));
            await WriteFileAsync(filePath, value.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
            return (JsonObject)value.DeepClone();
        }
        finally { gate.Release(); }
    }
    private async Task<JsonObject> ReadUnlockedAsync(CancellationToken ct)
    {
        if (!File.Exists(filePath)) return defaults?.Invoke() ?? new();
        return JsonNode.Parse(await File.ReadAllTextAsync(filePath, ct)) as JsonObject
            ?? throw new InvalidDataException($"Invalid settings file: {Path.GetFileName(filePath)}");
    }
    public static async Task WriteFileAsync(string path, string content, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                await stream.WriteAsync(bytes, ct);
                await stream.FlushAsync(ct);
                stream.Flush(true);
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
