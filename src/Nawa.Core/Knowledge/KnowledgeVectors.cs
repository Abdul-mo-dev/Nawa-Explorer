using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
namespace Nawa.Core.Knowledge;
public sealed partial class KnowledgeService
{
    private async Task<string> ProbeEmbeddingProfileAsync(string modelId, CancellationToken ct) => (await EmbedAsync(modelId, ["Nawa embedding profile"], ct)).Required("profile");
    private async Task<JsonObject> EmbedAsync(string modelId, IEnumerable<string> text, CancellationToken ct)
    {
        return (JsonObject)(await InvokeHostAsync("models.embed", new JsonObject { ["id"] = modelId, ["input"] = new JsonArray(text.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) }, ct))!;
    }
    private Task<JsonNode?> InvokeHostAsync(string method,JsonObject args,CancellationToken ct) => HostInvoke?.Invoke(method,args,ct) ?? throw new InvalidOperationException("Application services have not been connected.");
    public static IEnumerable<string> Chunk(string text, int size, int overlap)
    {
        if (size <= 0 || overlap < 0 || overlap >= size) throw new ArgumentOutOfRangeException(nameof(size));
        for (var offset = 0; offset < text.Length;)
        {
            var end = Math.Min(text.Length, offset + size);
            if (end < text.Length && char.IsSurrogatePair(text,end - 1)) end = end - 1 > offset ? end - 1 : end + 1;
            var part = text[offset..end].Trim(); if (part.Length > 0) yield return part;
            if (end == text.Length) break; offset = Math.Max(offset + 1,end - overlap); if (offset < text.Length && char.IsLowSurrogate(text[offset])) offset++;
        }
    }
    private static byte[] Encode(float[] vector) { if (vector.Any(x => !float.IsFinite(x))) throw new InvalidDataException("Invalid embedding vector."); var bytes = new byte[vector.Length * 4]; for (var i = 0; i < vector.Length; i++) System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), vector[i]); return bytes; }
    private static float[] ReadVector(JsonNode? value)
    {
        if (value is not JsonArray { Count: > 0 and <= 65536 }) throw new InvalidDataException("The embedding service returned an invalid vector.");
        var vector = value.Deserialize<float[]>() ?? throw new InvalidDataException("The embedding service returned no vector.");
        if (vector.Any(x => !float.IsFinite(x))) throw new InvalidDataException("The embedding service returned a non-finite vector.");
        return vector;
    }
    private static float[] Decode(byte[] bytes) { var vector = new float[bytes.Length / 4]; for (var i = 0; i < vector.Length; i++) vector[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4, 4)); return vector; }
    private static double Cosine(float[] a, float[] b) { double dot = 0, aa = 0, bb = 0; for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; } return aa == 0 || bb == 0 ? 0 : dot / Math.Sqrt(aa * bb); }
}
