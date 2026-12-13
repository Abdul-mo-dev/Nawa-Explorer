using System.Text.Json.Nodes;

namespace Nawa.Core.Models;

public static class RecommendedLocalModel
{
    public const string Repository = "unsloth/NVIDIA-Nemotron-3.5-Bolt-E4B-GGUF";
    public const string FileName = "NVIDIA-Nemotron-3.5-Bolt-E4B-UD-IQ3_XXS.gguf";
    public const string Name = "NVIDIA Nemotron 3.5 Bolt E4B · IQ3 XXS";
    public const string Alias = "nvidia-nemotron-3.5-bolt-e4b";
    public const string Sha256 = "e678b2bdc79a31a6f954062fedeb43b41e5bab105c3743a4d1a1926f2a9be173";
    public static JsonObject Describe() => new()
    {
        ["repository"] = Repository, ["fileName"] = FileName, ["name"] = Name, ["alias"] = Alias,
        ["sha256"] = Sha256,
        ["url"] = $"https://huggingface.co/{Repository}/blob/main/{FileName}"
    };
}

public sealed record LocalModelProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "Local model";
    public string Alias { get; init; } = "";
    public string Kind { get; init; } = "chat";
    public string ModelPath { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public int Port { get; init; } = 8080;
    public int ContextSize { get; init; } = 16384;
    public string GpuLayers { get; init; } = "auto";
    public int Threads { get; init; }
    public string Pooling { get; init; } = "model";
    public bool AutoStart { get; init; }
    public string[] ExtraArguments { get; init; } = [];
}

public sealed record LocalModelsConfiguration
{
    public long Revision { get; init; }
    public List<LocalModelProfile> Profiles { get; init; } = [];
}

public sealed record LocalModelFile(string Path, string Name, long Bytes);
public sealed record RemoteGgufFile(string Repository, string Revision, string Name, long Bytes, string Sha256);
public sealed record LocalBinaryAsset(long Id, string Tag, string Name, long Bytes, string Sha256, string Url);
public sealed record LocalDownloadProgress(string State = "idle", string Name = "", long Received = 0, long Total = 0, string? Error = null);
