using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Models;

namespace Nawa.Core.Agents;

public sealed record ApprovalRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string RunId { get; init; } = "";
    public string? ConversationId { get; init; }
    public string Tool { get; init; } = "";
    public string ArgumentsJson { get; init; } = "{}";
    public string ArgumentsHash { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Status { get; init; } = "pending";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DecidedAt { get; init; }
}

public sealed class ApprovalService
{
    private readonly ServicePersistence storage;
    private readonly NawaEventBus events;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> waiting = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool initialized;
    public ApprovalService(NawaEnvironment environment, NawaEventBus events) { storage = new(environment.DataDirectory); this.events = events; }
    private async Task<List<ApprovalRecord>> ReadUnsafeAsync(CancellationToken ct)
    {
        var records = await storage.ReadAsync("approvals", () => new List<ApprovalRecord>(), ct);
        if (!initialized)
        {
            // A prior process cannot release a tool in this process. Never revive stale approvals.
            records = records.Select(x => x.Status == "pending" ? x with { Status = "cancelled", DecidedAt = DateTimeOffset.UtcNow } : x).ToList();
            await storage.WriteAsync("approvals", records, ct); initialized = true;
        }
        return records;
    }
    private static JsonObject Public(ApprovalRecord record) => new()
    {
        ["id"] = record.Id, ["runId"] = record.RunId, ["conversationId"] = record.ConversationId,
        ["tool"] = record.Tool, ["arguments"] = JsonNode.Parse(record.ArgumentsJson), ["argumentsHash"] = record.ArgumentsHash,
        ["reason"] = record.Reason, ["status"] = record.Status, ["createdAt"] = record.CreatedAt, ["decidedAt"] = record.DecidedAt
    };
    public async Task<JsonArray> ListAsync(bool includeDecided = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try { return new JsonArray((await ReadUnsafeAsync(ct)).Where(x => includeDecided || x.Status == "pending").OrderByDescending(x => x.CreatedAt).Take(500).Select(x => (JsonNode?)Public(x)).ToArray()); }
        finally { gate.Release(); }
    }
    public async Task<JsonObject> RequireAsync(string runId, string? conversationId, string tool, JsonObject arguments, string reason, CancellationToken ct)
    {
        // Seal arguments before publishing the review. Only this captured copy is returned for execution.
        var serialized = arguments.ToJsonString();
        var record = new ApprovalRecord { RunId = runId, ConversationId = conversationId, Tool = tool, ArgumentsJson = serialized, ArgumentsHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized))).ToLowerInvariant(), Reason = reason };
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await gate.WaitAsync(ct);
        try
        {
            var records = await ReadUnsafeAsync(ct); records.Add(record);
            await storage.WriteAsync("approvals", records.OrderByDescending(x => x.CreatedAt).Take(5000).ToList(), ct);
            waiting[record.Id] = completion;
        }
        finally { gate.Release(); }
        events.Publish("approval.requested", Public(record), conversationId);
        try
        {
            if (!await completion.Task.WaitAsync(ct)) throw new UnauthorizedAccessException("The user denied this tool operation.");
            ct.ThrowIfCancellationRequested();
            return (JsonObject)JsonNode.Parse(serialized)!;
        }
        catch (OperationCanceledException)
        {
            await CancelAsync(record.Id); throw;
        }
        finally { waiting.TryRemove(record.Id, out _); }
    }
    public async Task<JsonObject> DecideAsync(string id, bool approved, CancellationToken ct = default)
    {
        ApprovalRecord updated; TaskCompletionSource<bool> completion;
        await gate.WaitAsync(ct);
        try
        {
            var records = await ReadUnsafeAsync(ct); var index = records.FindIndex(x => x.Id == id);
            if (index < 0 || records[index].Status != "pending" || !waiting.TryGetValue(id, out completion!)) throw new InvalidOperationException("This approval is no longer pending.");
            updated = records[index] with { Status = approved ? "approved" : "denied", DecidedAt = DateTimeOffset.UtcNow }; records[index] = updated;
            // The durable decision must succeed before the waiting tool is released.
            await storage.WriteAsync("approvals", records, ct);
        }
        finally { gate.Release(); }
        completion.TrySetResult(approved); events.Publish("approval.decided", Public(updated), updated.ConversationId); return Public(updated);
    }
    private async Task CancelAsync(string id)
    {
        await gate.WaitAsync();
        try
        {
            var records = await ReadUnsafeAsync(CancellationToken.None); var index = records.FindIndex(x => x.Id == id);
            if (index < 0 || records[index].Status != "pending") return;
            records[index] = records[index] with { Status = "cancelled", DecidedAt = DateTimeOffset.UtcNow }; await storage.WriteAsync("approvals", records);
            events.Publish("approval.decided", Public(records[index]), records[index].ConversationId);
        }
        finally { gate.Release(); }
    }
}
