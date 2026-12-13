using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;

namespace Nawa.Documents.Tests;

public sealed class PresentationNarrationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-narration-" + Guid.NewGuid().ToString("N"));
    public PresentationNarrationTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Slide(JsonObject snapshot) => snapshot["structure"]!["slides"]![0]!.AsObject();
    [Fact]
    public void WavDurationUsesAudioSamplesAndRejectsForgedLengths()
    {
        var wave = NarrationAudio.FromPcm(new byte[64000]); Assert.Equal(2000, NarrationAudio.WaveDurationMilliseconds(wave));
        var damaged = wave.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(28), 16000); Assert.Throws<DocumentOperationException>(() => NarrationAudio.WaveDurationMilliseconds(damaged));
        damaged = wave.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(40), 999999); Assert.Throws<InvalidDataException>(() => NarrationAudio.WaveDurationMilliseconds(damaged));
        damaged = wave.ToArray(); BinaryPrimitives.WriteUInt16LittleEndian(damaged.AsSpan(20), 3); Assert.Equal("NARRATION_FORMAT", Assert.Throws<DocumentOperationException>(() => NarrationAudio.WaveDurationMilliseconds(damaged)).Code);
        Assert.Throws<ArgumentException>(() => NarrationAudio.FromPcm(new byte[3]));
        Assert.False(PresentationPlayback.TryMotion("M 0 0 ?? L 1 1 E", .5, out _, out _)); Assert.False(PresentationPlayback.TryMotion("L 0 0 L 1 1 E", .5, out _, out _)); Assert.False(PresentationPlayback.TryMotion("M 0 0 E L 1 1", .5, out _, out _));
    }
    [Fact]
    public async Task NarrationEmbedsStandardTimingReplacesOnlyOwnAudioAndPreservesAnimations()
    {
        var engine = new DocumentEngine(); await using var session = await engine.CreateAsync(Path.Combine(folder, "narration.pptx"), "slides", "Narration", "");
        var audio = NarrationAudio.FromPcm(new byte[32000]); var args = new JsonObject { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(audio) };
        await session.ExecuteAsync("insert_media", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(audio), ["kind"] = "audio", ["name"] = "Other audio" });
        await session.ExecuteAsync("set_shape_animation", new() { ["slideId"] = "256", ["shapeId"] = "2", ["type"] = "fade", ["trigger"] = "click" });
        await session.ExecuteAsync("set_narration", args); var slide = Slide(await session.ReadAsync()); var narration = Assert.Single(slide["shapes"]!.AsArray(), n => n!["narration"]?.ToString() == "true")!;
        Assert.True(narration["mediaHidden"]!.GetValue<bool>()); Assert.Equal(1000, narration["mediaDurationMs"]!.GetValue<double>()); Assert.Equal(audio, PresentationMedia.Read(await session.BytesAsync(), narration["mediaPart"]!.ToString()).Bytes);
        var playback = slide["playback"]!.AsObject(); var play = Assert.Single(playback["effects"]!.AsArray(), e => e!["kind"]!.ToString() == "media")!;
        Assert.Equal(0, play["step"]!.GetValue<int>()); Assert.Equal("play", play["action"]!.ToString()); Assert.Equal(1, PresentationPlayback.Steps(playback)); Assert.Equal(1000, playback["transition"]!["advanceAfterMs"]!.GetValue<double>());
        var oldPart = narration["mediaPart"]!.ToString(); await session.ExecuteAsync("set_narration", args); var after = await session.BytesAsync();
        using (var memory = new MemoryStream(after)) using (var zip = new ZipArchive(memory, ZipArchiveMode.Read)) { Assert.Null(zip.GetEntry(oldPart)); Assert.Equal(4, zip.Entries.Count(e => e.FullName.StartsWith("ppt/media/", StringComparison.Ordinal))); }
        await session.SaveAsync(); using (var office = PresentationDocument.Open(session.Path, false)) { var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(office).Take(12).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        await session.ExecuteAsync("remove_narration", new() { ["slideId"] = "256" }); slide = Slide(await session.ReadAsync());
        Assert.DoesNotContain(slide["shapes"]!.AsArray(), e => e!["narration"]?.ToString() == "true"); Assert.Single(slide["shapes"]!.AsArray(), e => e!["kind"]!.ToString() == "media"); Assert.Single(slide["playback"]!["effects"]!.AsArray(), e => e!["kind"]!.ToString() == "fade");
        var revision = (await session.ReadAsync())["revision"]!.GetValue<long>(); await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("set_narration", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(audio), ["durationMs"] = 2000 })); Assert.Equal(revision, (await session.ReadAsync())["revision"]!.GetValue<long>());
    }
}
