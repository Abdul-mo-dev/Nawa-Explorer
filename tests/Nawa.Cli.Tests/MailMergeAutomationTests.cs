using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Nawa.Documents;
using ProEdit.Documents;

namespace Nawa.Cli.Tests;

public sealed class MailMergeAutomationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-cli-merge-" + Guid.NewGuid().ToString("N"));
    public MailMergeAutomationTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string FilePath(string name) => Path.Combine(folder, name);
    private NativeToolHost Host(bool write = true) => new(new PathPolicy([folder], write, folder));

    [Fact]
    public async Task FixedToolsImportPreviewAndExportRealFieldsWithoutChangingTemplate()
    {
        var source = Template(); var path = FilePath("template.docx"); await File.WriteAllBytesAsync(path, source);
        var csv = FilePath("people.csv"); await File.WriteAllTextAsync(csv, "Name,path\r\n日本語,/literal/recipient/data\r\nالعربية,C:\\recipient-data\r\n");
        var host = Host(); var imported = (await host.InvokeAsync("mailmerge_import", new() { ["path"] = csv }, default))!;
        Assert.Equal(2, imported["records"]!.AsArray().Count); Assert.True(imported["untrustedContent"]!.GetValue<bool>());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(csv))), imported["sourceHash"]!.GetValue<string>());
        var record = imported["records"]![0]!.DeepClone();
        var preview = (await Host(false).InvokeAsync("mailmerge_preview", new() { ["path"] = path, ["record"] = record }, default))!;
        var previewBytes = Convert.FromBase64String(preview["base64"]!.GetValue<string>());
        Assert.Contains("日本語", Text(previewBytes)); Assert.Contains("/literal/recipient/data", Text(previewBytes)); Assert.True(preview["readOnlyPreview"]!.GetValue<bool>());
        var output = FilePath("letters.docx"); var request = new JsonObject { ["path"] = path, ["out"] = output, ["expectedFileRevision"] = preview["sourceHash"]!.DeepClone(), ["records"] = imported["records"]!.DeepClone() };
        var result = (await host.InvokeAsync("mailmerge_export", request, default))!;
        Assert.Equal(2, result["records"]!.GetValue<int>()); Assert.Contains("日本語", Text(await File.ReadAllBytesAsync(output))); Assert.Contains("العربية", Text(await File.ReadAllBytesAsync(output)));
        Assert.Equal(source, await File.ReadAllBytesAsync(path)); Assert.Equal("not-checked", result["verificationStatus"]!.GetValue<string>());
        request["out"] = FilePath("letters.zip"); request["mode"] = "archive";
        await host.InvokeAsync("mailmerge_export", request, default); using var archive = ZipFile.OpenRead(FilePath("letters.zip")); Assert.Equal(2, archive.Entries.Count);
        Assert.All(archive.Entries, entry => Assert.EndsWith(".docx", entry.FullName));
    }

    [Fact]
    public async Task WriteGrantReviewedHashRootAndNewDestinationAreEnforced()
    {
        var source = Template(); var path = FilePath("template.docx"); await File.WriteAllBytesAsync(path, source);
        var output = FilePath("output.docx"); var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        var args = new JsonObject { ["path"] = path, ["out"] = output, ["records"] = new JsonArray(new JsonObject { ["Name"] = "Reviewed", ["path"] = "literal" }), ["expectedFileRevision"] = hash };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host(false).InvokeAsync("mailmerge_export", args, default)); Assert.False(File.Exists(output));
        args["expectedFileRevision"] = new string('0', 64); Assert.Equal("FILE_CHANGED", (await Assert.ThrowsAsync<DocumentOperationException>(() => Host().InvokeAsync("mailmerge_export", args, default))).Code);
        args.Remove("expectedFileRevision"); await Assert.ThrowsAsync<ArgumentException>(() => Host().InvokeAsync("mailmerge_export", args, default));
        args["expectedFileRevision"] = hash; args["out"] = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".docx");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host().InvokeAsync("mailmerge_export", args, default));
        args["out"] = output; await File.WriteAllTextAsync(output, "keep me"); await Assert.ThrowsAsync<IOException>(() => Host().InvokeAsync("mailmerge_export", args, default));
        Assert.Equal("keep me", await File.ReadAllTextAsync(output)); Assert.Equal(source, await File.ReadAllBytesAsync(path)); Assert.Empty(Directory.GetFiles(folder, ".nawa-mailmerge-*"));
    }

    [Fact]
    public async Task CommandLineAndMcpDiscoverTheSameBoundedTools()
    {
        var path = FilePath("template.docx"); var bytes = Template(); await File.WriteAllBytesAsync(path, bytes); var output = new StringWriter(); var errors = new StringWriter();
        var record = "{\"Name\":\"CLI merged\",\"path\":\"literal\"}";
        Assert.Equal(0, await CliRunner.RunAsync(["mailmerge", "preview", path, "--record", record, "--json"], new StringReader(""), output, errors));
        var response = JsonNode.Parse(output.ToString())!; Assert.Equal("ok", response["status"]!.GetValue<string>());
        var host = Host(false); Assert.False(host.Tools.Single(tool => tool.Name == "mailmerge_import").Mutating); Assert.False(host.Tools.Single(tool => tool.Name == "mailmerge_preview").Mutating); Assert.True(host.Tools.Single(tool => tool.Name == "mailmerge_export").Mutating);
        Assert.Contains("expectedFileRevision", host.Tools.Single(tool => tool.Name == "mailmerge_export").InputSchema["required"]!.AsArray().Select(value => value!.GetValue<string>()));
        output.GetStringBuilder().Clear(); var destination = FilePath("cli.docx");
        Assert.Equal(0, await CliRunner.RunAsync(["mailmerge", "export", path, "--records", "[" + record + "]", "--out", destination, "--expected-file-revision", Convert.ToHexStringLower(SHA256.HashData(bytes)), "--json"], new StringReader(""), output, errors));
        Assert.Contains("CLI merged", Text(await File.ReadAllBytesAsync(destination))); Assert.Empty(errors.ToString());
    }

    private static byte[] Template()
    {
        var document = new Document(); document.Blocks.Clear();
        foreach (var name in new[] { "Name", "path" }) { var paragraph = new ParagraphBlock(); paragraph.Inlines.Add(new FieldStartInline(" MERGEFIELD \"" + name + "\"")); paragraph.Inlines.Add(new FieldSeparatorInline()); paragraph.Inlines.Add(new RunInline("«" + name + "»")); paragraph.Inlines.Add(new FieldEndInline()); document.Blocks.Add(paragraph); }
        return NativeWordDocumentCodec.Save(document);
    }
    private static string Text(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var input = archive.GetEntry("word/document.xml")!.Open();
        return string.Concat(XDocument.Load(input).Descendants(XName.Get("t", "http://schemas.openxmlformats.org/wordprocessingml/2006/main")).Select(value => value.Value));
    }
}
