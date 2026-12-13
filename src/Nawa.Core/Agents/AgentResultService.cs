using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Nawa.Core.Contracts;
using Nawa.Core.Models;
using Nawa.Core.Storage;
using Nawa.Core.Security;

namespace Nawa.Core.Agents;

/// <summary>Durable output receipts. Recording an output never constitutes a successful check.</summary>
internal sealed class AgentResultService
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private readonly AtomicJsonStore store;
    private readonly IConversationStore conversations;
    private readonly NawaEventBus events;
    private readonly Func<string, JsonObject, CancellationToken, Task<JsonNode?>> host;
    private readonly SemaphoreSlim checks = new(2, 2);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public AgentResultService(NawaEnvironment environment, IConversationStore conversations, NawaEventBus events,
        Func<string, JsonObject, CancellationToken, Task<JsonNode?>> host)
    {
        store = new(Path.Combine(environment.DataDirectory, "task-results.json"), () => new() { ["artifacts"] = new JsonArray() });
        this.conversations = conversations; this.events = events; this.host = host;
    }

    public async Task<JsonObject> RegisterAsync(string conversationId, string runId, string path, string operation, string tool, CancellationToken ct)
    {
        await EnsureConversationAsync(conversationId, ct);
        path = Path.GetFullPath(path);
        var info = Info(path);
        var receipt = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString("N"), ["revision"] = Guid.NewGuid().ToString("N"), ["conversationId"] = conversationId, ["runId"] = runId,
            ["path"] = path, ["name"] = Path.GetFileName(path), ["physicalPath"] = AgentTools.PhysicalPath(path),
            ["operation"] = operation, ["tool"] = tool, ["recordedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["size"] = info.Length, ["sourceStamp"] = Stamp(info), ["checks"] = new JsonArray(), ["verificationStatus"] = "not-checked"
        };
        await store.UpdateAsync(state =>
        {
            var list = state["artifacts"]!.AsArray();
            var previous = list.OfType<JsonObject>().FirstOrDefault(x => x.Text("conversationId") == conversationId && x.Text("runId") == runId && Paths.Equals(x.Text("path"), path));
            if (previous is not null)
            {
                receipt["id"] = previous["id"]!.DeepClone();
                if (previous.Text("operation") == "created") receipt["operation"] = "created";
                list.Remove(previous);
            }
            if (list.Count >= 10_000) throw new IOException("The output inventory is full. Archive older conversations before adding more outputs.");
            list.Add(receipt.DeepClone()); return state;
        }, ct);
        events.Publish("chat.artifacts", new JsonObject { ["runId"] = runId, ["artifactId"] = receipt["id"]!.DeepClone() }, conversationId);
        return Current(receipt);
    }

    public async Task<JsonArray> ListAsync(string conversationId, string? runId, CancellationToken ct, AgentSecurityScope? scope = null)
    {
        await EnsureConversationAsync(conversationId, ct);
        var records = (await store.ReadAsync(ct))["artifacts"]!.AsArray().OfType<JsonObject>()
            .Where(x => x.Text("conversationId") == conversationId && (string.IsNullOrEmpty(runId) || x.Text("runId") == runId))
            .Where(x => scope is null || scope.CanRead(x.Required("path")));
        return new JsonArray(records.Select(x => (JsonNode?)Current(x)).ToArray());
    }

    public async Task<JsonObject> CheckAsync(string conversationId, string artifactId, CancellationToken ct, AgentSecurityScope? scope = null)
    {
        await EnsureConversationAsync(conversationId, ct);
        var receipt = (await store.ReadAsync(ct))["artifacts"]!.AsArray().OfType<JsonObject>().FirstOrDefault(x => x.Text("conversationId") == conversationId && x.Text("id") == artifactId)?.Copy()
            ?? throw new KeyNotFoundException("This output is no longer available in the conversation.");
        scope?.RequirePath(receipt.Required("path"));
        await checks.WaitAsync(ct);
        try
        {
            var findings = new JsonArray(); var path = receipt.Required("path"); var stamp = ""; var fingerprint = "";
            try
            {
                AssertSamePath(receipt);
                scope?.RequirePath(path);
                var before = Info(path); stamp = Stamp(before);
                if (before.Length > MaximumBytes) throw new OutputCheckLimitException("Output checks are limited to 64 MiB. The file can still be opened in an appropriate application.");
                var bytes = await ReadBoundedAsync(path, ct); fingerprint = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                findings.Add(Check("readable", "passed", fingerprint, "The complete bounded file was read."));
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is ".docx" or ".xlsx" or ".pptx" or ".docm" or ".xlsm" or ".pptm" or ".dotx" or ".xltx" or ".potx" or ".ppsx")
                {
                    ValidateOffice(bytes, extension); findings.Add(Check("openxml-package", "passed", fingerprint, "Package structure, main part and XML are readable; visual layout was not evaluated."));
                    await CheckDocumentExtractionAsync(path, findings, fingerprint, ct);
                }
                else if (extension == ".pdf")
                {
                    if (bytes.Length < 8 || !Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024)).Contains("%PDF-", StringComparison.Ordinal)) throw new InvalidDataException("No PDF header was found.");
                    await CheckDocumentExtractionAsync(path, findings, fingerprint, ct);
                }
                else if (extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff")
                    findings.Add(Check("image-decoding", "not-checked", fingerprint, "File readability was checked. Open the native image preview to inspect image decoding and appearance."));
                else
                {
                    var text = DecodeText(bytes); findings.Add(Check("text-encoding", "passed", fingerprint, "Text decoding succeeded without replacement characters."));
                    if (extension is ".json" or ".jsonl" or ".ndjson")
                    {
                        if (extension == ".json") using (JsonDocument.Parse(text)) { }
                        else foreach (var line in text.Split('\n').Where(x => !string.IsNullOrWhiteSpace(x))) using (JsonDocument.Parse(line)) { }
                        findings.Add(Check("json-syntax", "passed", fingerprint, "JSON syntax is valid."));
                    }
                    else if (extension is ".xml" or ".svg")
                    {
                        ValidateXml(new MemoryStream(bytes, false)); findings.Add(Check("xml-syntax", "passed", fingerprint, "XML is well formed with DTDs and external resolution disabled."));
                    }
                    else findings.Add(Check("content-review", "not-checked", fingerprint, "Content correctness, source-code execution and visual appearance require their own checks."));
                }
                AssertSamePath(receipt);
                if (stamp != Stamp(Info(path))) throw new IOException("The file changed during its check. Check the current output again.");
                receipt["fingerprint"] = fingerprint; receipt["sourceStamp"] = stamp;
                receipt["size"] = bytes.Length;
                receipt["verificationStatus"] = findings.OfType<JsonObject>().Any(x => x.Text("status") == "not-checked") ? "partially-checked" : "passed";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or XmlException or DecoderFallbackException or NotSupportedException)
            {
                findings.Add(Check("format-check", ex is OutputCheckLimitException ? "not-checked" : "failed", fingerprint, ex.Message));
                receipt["verificationStatus"] = ex is OutputCheckLimitException ? "not-checked" : "failed";
            }
            if (stamp.Length > 0)
            {
                try { if (Stamp(Info(path)) == stamp) { receipt["sourceStamp"] = stamp; if (fingerprint.Length > 0) receipt["fingerprint"] = fingerprint; } }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            receipt["checks"] = findings; receipt["checkedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var originalId = receipt.Required("id"); var originalRevision = receipt.Required("revision");
            await EnsureConversationAsync(conversationId, ct);
            await store.UpdateAsync(state =>
            {
                var list = state["artifacts"]!.AsArray();
                var current = list.OfType<JsonObject>().FirstOrDefault(x => x.Text("id") == originalId && x.Text("conversationId") == conversationId);
                if (current is null || current.Text("revision") != originalRevision) throw new IOException("The output was replaced while its check was running. Check the latest result.");
                var index = list.IndexOf(current); list[index] = receipt.DeepClone(); return state;
            }, ct);
            events.Publish("chat.artifacts", new JsonObject { ["runId"] = receipt["runId"]?.DeepClone(), ["artifactId"] = artifactId }, conversationId);
            return Current(receipt);
        }
        finally { checks.Release(); }
    }

    private async Task CheckDocumentExtractionAsync(string path, JsonArray findings, string fingerprint, CancellationToken ct)
    {
        try
        {
            var extracted = await host("documents.extract", new JsonObject { ["path"] = path }, ct) as JsonObject;
            if (extracted is null || !extracted.ContainsKey("text")) throw new NotSupportedException("Document extraction validation is unavailable for this format.");
            findings.Add(Check("document-readability", "passed", fingerprint, "The native document engine parsed this file. This does not establish visual or semantic correctness."));
        }
        catch (NotSupportedException ex) { findings.Add(Check("document-readability", "not-checked", fingerprint, ex.Message)); }
    }

    private static JsonObject Current(JsonObject original)
    {
        var result = original.Copy(); result.Remove("physicalPath");
        try
        {
            AssertSamePath(original); var info = Info(original.Required("path"));
            var changed = original.Text("sourceStamp") != Stamp(info);
            result["availability"] = changed ? "changed" : "available";
            if (changed) result["verificationStatus"] = "stale";
            result["canOpen"] = info.Length <= MaximumBytes;
            result["currentSize"] = info.Length;
        }
        catch (FileNotFoundException) { result["availability"] = "missing"; result["canOpen"] = false; result["verificationStatus"] = "stale"; }
        catch (DirectoryNotFoundException) { result["availability"] = "missing"; result["canOpen"] = false; result["verificationStatus"] = "stale"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result["availability"] = "unavailable"; result["canOpen"] = false; result["verificationStatus"] = "stale"; result["availabilityError"] = ex.Message; }
        return result;
    }

    private static FileInfo Info(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("The output file is missing.");
        if (info.LinkTarget is not null || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("Output checks require a regular file, not a symbolic link or directory.");
        return info;
    }
    private static void AssertSamePath(JsonObject receipt)
    {
        if (!Paths.Equals(AgentTools.PhysicalPath(receipt.Required("path")), receipt.Required("physicalPath"))) throw new IOException("The output path now points to a different location.");
    }
    private static string Stamp(FileInfo info) => $"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{info.CreationTimeUtc.Ticks}";
    private static JsonObject Check(string kind, string status, string fingerprint, string detail) => new() { ["kind"] = kind, ["status"] = status, ["fingerprint"] = fingerprint, ["checkedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["details"] = new JsonArray(detail) };
    private async Task EnsureConversationAsync(string id, CancellationToken ct) { if (await conversations.GetAsync(id, ct) is null) throw new KeyNotFoundException("This conversation is no longer available."); }

    private static async Task<byte[]> ReadBoundedAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (stream.Length > MaximumBytes) throw new OutputCheckLimitException("The file exceeds the output check size limit.");
        using var result = new MemoryStream((int)stream.Length); var buffer = new byte[65536];
        while (true) { var read = await stream.ReadAsync(buffer, ct); if (read == 0) break; if (result.Length + read > MaximumBytes) throw new OutputCheckLimitException("The file grew beyond the output check limit."); await result.WriteAsync(buffer.AsMemory(0, read), ct); }
        return result.ToArray();
    }
    private static string DecodeText(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true), true);
        var text = reader.ReadToEnd(); if (text.Contains('\0')) throw new InvalidDataException("This file is binary or uses an unsupported text encoding."); return text;
    }
    private static void ValidateOffice(byte[] bytes, string extension)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        if (archive.Entries.Count > 10_000 || archive.Entries.Sum(x => x.Length) > 256L * 1024 * 1024) throw new OutputCheckLimitException("Office package expansion exceeds the validation limit.");
        var main = extension is ".xlsx" or ".xlsm" or ".xltx" ? "xl/workbook.xml" : extension is ".pptx" or ".pptm" or ".potx" or ".ppsx" ? "ppt/presentation.xml" : "word/document.xml";
        foreach (var required in new[] { "[Content_Types].xml", "_rels/.rels", main }) if (archive.GetEntry(required) is null) throw new InvalidDataException("Office package is missing " + required + ".");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if (!names.Add(entry.FullName) || entry.FullName.Split('/').Any(x => x == "..")) throw new InvalidDataException("Office package contains duplicate or unsafe part names.");
            if (!entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Length > 16 * 1024 * 1024) throw new OutputCheckLimitException("An XML part exceeds the validation limit.");
            using var part = entry.Open(); ValidateXml(part);
        }
    }
    private static void ValidateXml(Stream source)
    {
        using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024, CloseInput = false });
        while (reader.Read()) { }
    }
    private sealed class OutputCheckLimitException(string message) : IOException(message);
}
