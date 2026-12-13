using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class PresentationAdvancedTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-slide-advanced-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public PresentationAdvancedTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string PathFor(string name) => Path.Combine(folder, name);
    private static JsonObject Slide(JsonObject snapshot) => snapshot["structure"]!["slides"]![0]!.AsObject();

    [Fact]
    public void NativeGlbRendersDepthBoundedGeometryAndBindPoseWithoutExternalResources()
    {
        var source = Model(); var original = source.ToArray(); using var model = NativeGlbModel.Read(source);
        Assert.Equal(1, model.TriangleCount); using var image = SKBitmap.Decode(model.RenderPng(240, 180));
        Assert.True(image.GetPixel(120, 90).Red > 220); Assert.Equal(255, image.GetPixel(120, 90).Alpha); Assert.Equal(0, image.GetPixel(0, 0).Alpha);
        using var back = SKBitmap.Decode(model.RenderPng(240, 180, rotationY: 180)); Assert.All(back.Pixels, pixel => Assert.Equal(0, pixel.Alpha)); Assert.Equal(original, source);
        using var skinned = NativeGlbModel.Read(Model(skin: true)); Assert.Equal(.5f, skinned.Center.X, 5); using var bindPose = SKBitmap.Decode(skinned.RenderPng(240, 180)); Assert.True(bindPose.GetPixel(120, 90).Red > 220);
        Assert.Equal("MODEL_EXTERNAL_RESOURCE", Assert.Throws<DocumentOperationException>(() => NativeGlbModel.Read(Model(json => json["buffers"]![0]!["uri"] = "https://example.invalid/buffer.bin"))).Code);
        Assert.Throws<InvalidDataException>(() => NativeGlbModel.Read(Model(json => json["bufferViews"]![0]!["byteLength"] = 999999)));
        Assert.Equal("MODEL_EXTENSION", Assert.Throws<DocumentOperationException>(() => NativeGlbModel.Read(Model(json => json["extensionsRequired"] = new JsonArray("KHR_draco_mesh_compression")))).Code);
    }

    [Fact]
    public async Task GlbRoundTripsPowerPointModelFallbackViewAndSynchronizedGeometry()
    {
        var modelBytes = Model(); await using var session = await engine.CreateAsync(PathFor("model.pptx"), "slides", "Model", "");
        await session.ExecuteAsync("insert_model3d", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(modelBytes), ["width"] = 4, ["height"] = 3 });
        var shape = Assert.Single(Slide(await session.ReadAsync())["shapes"]!.AsArray(), n => n!["kind"]!.ToString() == "model3d")!.AsObject(); var id = shape["id"]!.ToString(); var modelPart = shape["modelPart"]!.ToString(); var firstPoster = Part(await session.BytesAsync(), shape["imagePart"]!.ToString());
        await session.ExecuteAsync("set_model_view", new() { ["slideId"] = "256", ["shapeId"] = id, ["rotationZ"] = 90, ["zoom"] = 1.2 });
        shape = Assert.Single(Slide(await session.ReadAsync())["shapes"]!.AsArray(), n => n!["kind"]!.ToString() == "model3d")!.AsObject();
        Assert.Equal(90, shape["modelView"]!["rotationZ"]!.GetValue<double>()); Assert.NotEqual(firstPoster, Part(await session.BytesAsync(), shape["imagePart"]!.ToString())); Assert.Equal(modelBytes, Part(await session.BytesAsync(), modelPart));
        await session.ExecuteAsync("set_shape_bounds", new() { ["slideId"] = "256", ["shapeId"] = id, ["x"] = 2, ["y"] = 1, ["width"] = 6, ["height"] = 4 });
        await session.ExecuteAsync("duplicate_shape", new() { ["slideId"] = "256", ["shapeId"] = id });
        var objects = Slide(await session.ReadAsync())["shapes"]!.AsArray().OfType<JsonObject>().Where(n => n["kind"]!.ToString() == "model3d").ToArray(); Assert.Equal(2, objects.Length); Assert.NotEqual(objects[0]["id"]!.ToString(), objects[1]["id"]!.ToString());
        await session.SaveAsync(); using var office = PresentationDocument.Open(session.Path, false); var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(office).Take(12).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
        var slide = XDocument.Parse(Encoding.UTF8.GetString(Part(await session.BytesAsync(), office.PresentationPart!.SlideParts.First().Uri.ToString().TrimStart('/'))));
        var alternatives = slide.Descendants(XName.Get("AlternateContent", "http://schemas.openxmlformats.org/markup-compatibility/2006")).ToArray(); Assert.Equal(2, alternatives.Length);
        foreach (var alternative in alternatives) { var frameExtent = alternative.Descendants(P + "xfrm").Single().Element(A + "ext")!; var pictureExtent = alternative.Descendants(P + "pic").Single().Element(P + "spPr")!.Element(A + "xfrm")!.Element(A + "ext")!; Assert.Equal(frameExtent.ToString(), pictureExtent.ToString()); }
    }

    [Fact]
    public async Task NativeTimelineRunsClickWithAfterAndRetainsValidPowerPointTiming()
    {
        await using var session = await engine.CreateAsync(PathFor("animation.pptx"), "slides", "Animated", "");
        await session.ExecuteAsync("set_shape_animation", new() { ["slideId"] = "256", ["shapeId"] = "2", ["type"] = "fade", ["trigger"] = "click", ["durationMs"] = 1000 });
        await session.ExecuteAsync("set_shape_animation", new() { ["slideId"] = "256", ["shapeId"] = "2", ["type"] = "rotate", ["category"] = "emph", ["trigger"] = "with", ["durationMs"] = 1000, ["degrees"] = 180, ["append"] = true });
        await session.ExecuteAsync("set_shape_animation", new() { ["slideId"] = "256", ["shapeId"] = "2", ["type"] = "motion", ["trigger"] = "after", ["durationMs"] = 500, ["path"] = "M 0 0 L 0.25 0 E", ["append"] = true });
        await session.ExecuteAsync("set_transition", new() { ["slideId"] = "256", ["type"] = "push", ["direction"] = "r", ["durationMs"] = 800, ["advanceAfterMs"] = 5000 });
        var playback = Slide(await session.ReadAsync())["playback"]!.AsObject(); Assert.Equal(1, PresentationPlayback.Steps(playback)); Assert.Equal(1500, PresentationPlayback.StepDuration(playback, 1));
        Assert.Equal(0, PresentationPlayback.Evaluate(playback, 0, new Dictionary<int, double>())["2"].Opacity);
        var middle = PresentationPlayback.Evaluate(playback, 500, new Dictionary<int, double> { [1] = 0 })["2"]; Assert.Equal(.5, middle.Opacity, 6); Assert.Equal(90, middle.Rotation, 6);
        var motion = PresentationPlayback.Evaluate(playback, 1250, new Dictionary<int, double> { [1] = 0 })["2"]; Assert.Equal(.125, motion.X, 6); Assert.Equal(1, motion.Opacity);
        Assert.Equal(800, playback["transition"]!["durationMs"]!.GetValue<double>());
        await session.SaveAsync(); using (var office = PresentationDocument.Open(session.Path, false)) { var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(office).Select(e => e.Description + " " + e.Path?.XPath).Take(12).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        await session.ExecuteAsync("delete_shape", new() { ["slideId"] = "256", ["shapeId"] = "2" }); Assert.Empty(Slide(await session.ReadAsync())["playback"]!["effects"]!.AsArray());
    }

    [Fact]
    public async Task NativeObjectSelectionRetainsModelAlternativeContentAcrossGroupDuplicateAndClipboard()
    {
        var original = Model(); await using var source = await engine.CreateAsync(PathFor("model-selection.pptx"), "slides", "Model selection", "");
        await source.ExecuteAsync("insert_model3d", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(original), ["width"] = 4, ["height"] = 3 });
        var model = Slide(await source.ReadAsync())["shapes"]!.AsArray().OfType<JsonObject>().Single(s => s["kind"]!.ToString() == "model3d"); var modelId = model["id"]!.ToString();
        await source.ExecuteAsync("group_shapes", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray("2", modelId) }); var groupId = Slide(await source.ReadAsync())["groups"]![0]!["id"]!.ToString();
        await source.ExecuteAsync("ungroup_shape", new() { ["slideId"] = "256", ["shapeId"] = groupId });
        Assert.Single(Slide(await source.ReadAsync())["shapes"]!.AsArray().OfType<JsonObject>(), s => s["kind"]!.ToString() == "model3d");
        await source.ExecuteAsync("duplicate_shapes", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray(modelId) });
        Assert.Equal(2, Slide(await source.ReadAsync())["shapes"]!.AsArray().OfType<JsonObject>().Count(s => s["kind"]!.ToString() == "model3d"));
        var payload = PresentationShapeClipboard.Copy(await source.BytesAsync(), "256", new[] { modelId });
        await using var target = await engine.CreateAsync(PathFor("model-pasted.pptx"), "slides", "Pasted model", "");
        await target.ExecuteAsync("paste_shapes", new() { ["slideId"] = "256", ["payload"] = payload });
        var pasted = Slide(await target.ReadAsync())["shapes"]!.AsArray().OfType<JsonObject>().Single(s => s["kind"]!.ToString() == "model3d"); Assert.Equal(original, Part(await target.BytesAsync(), pasted["modelPart"]!.ToString()));
        using (var nativeModel = PresentationModel3d.Open(await target.BytesAsync(), pasted["modelPart"]!.ToString())) Assert.NotEmpty(nativeModel.RenderPng(64, 64));
        foreach (var bytes in new[] { await source.BytesAsync(), await target.BytesAsync() })
        {
            using var office = PresentationDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(office).Select(e => e.Description + " " + e.Path?.XPath).Take(12).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
            var xml = XDocument.Parse(Encoding.UTF8.GetString(Part(bytes, office.PresentationPart!.SlideParts.First().Uri.ToString().TrimStart('/'))));
            XNamespace mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
            foreach (var alternative in xml.Descendants(mc + "AlternateContent"))
            {
                Assert.Single(alternative.Descendants(P + "cNvPr").Select(e => e.Attribute("id")!.Value).Distinct());
                var frame = alternative.Element(mc + "Choice")!.Element(P + "graphicFrame")!.Element(P + "xfrm")!;
                var fallback = alternative.Element(mc + "Fallback")!.Element(P + "pic")!.Element(P + "spPr")!.Element(A + "xfrm")!;
                foreach (var (child, attribute) in new[] { ("off", "x"), ("off", "y"), ("ext", "cx"), ("ext", "cy") })
                    Assert.Equal((long?)fallback.Element(A + child)!.Attribute(attribute), (long?)frame.Element(A + child)!.Attribute(attribute));
            }
        }
    }

    [Fact]
    public async Task EmbeddedAudioAndImageCropKeepOriginalMediaAndRejectPlaylists()
    {
        await using var session = await engine.CreateAsync(PathFor("media.pptx"), "slides", "Media", ""); var wav = new byte[44 + 160]; Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8); Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16); BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20), 1); BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22), 1); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 8000); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), 16000); BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32), 2); BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34), 16); Encoding.ASCII.GetBytes("data").CopyTo(wav, 36); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), 160);
        await session.ExecuteAsync("insert_media", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(wav), ["kind"] = "audio" });
        var media = Assert.Single(Slide(await session.ReadAsync())["shapes"]!.AsArray(), n => n!["kind"]!.ToString() == "media")!; Assert.Equal("audio", media["mediaKind"]!.ToString()); Assert.Equal(wav, PresentationMedia.Read(await session.BytesAsync(), media["mediaPart"]!.ToString()).Bytes);
        Assert.Equal("MEDIA_FORMAT", Assert.Throws<DocumentOperationException>(() => PresentationMedia.Inspect(Encoding.UTF8.GetBytes("#EXTM3U\nhttps://example.invalid/song"))).Code);
        using var surface = SKSurface.Create(new SKImageInfo(80, 40)); surface.Canvas.Clear(SKColors.Red); using var blue = new SKPaint { Color = SKColors.Blue }; surface.Canvas.DrawRect(40, 0, 40, 40, blue); using var raster = surface.Snapshot(); using var png = raster.Encode(SKEncodedImageFormat.Png, 100); var original = png.ToArray();
        await session.ExecuteAsync("insert_image", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(original) }); var picture = Assert.Single(Slide(await session.ReadAsync())["shapes"]!.AsArray(), n => n!["kind"]!.ToString() == "image")!;
        await session.ExecuteAsync("set_picture_crop", new() { ["slideId"] = "256", ["shapeId"] = picture["id"]!.ToString(), ["left"] = .5 }); var state = Slide(await session.ReadAsync());
        var cropped = Assert.Single(state["shapes"]!.AsArray(), n => n!["kind"]!.ToString() == "image")!.AsObject(); Assert.Equal(original, Part(await session.BytesAsync(), cropped["imagePart"]!.ToString()));
        using var renderer = new SlideRenderer(); renderer.LoadImages(await session.BytesAsync(), [cropped["imagePart"]!.ToString()]); using var rendered = SKBitmap.Decode(renderer.Png(new() { ["shapes"] = new JsonArray(cropped.DeepClone()) }, 960, 540)); Assert.Equal(SKColors.Blue, rendered.GetPixel(120, 120));
    }

    private static byte[] Part(byte[] bytes, string name) { using var input = new MemoryStream(bytes); using var archive = new ZipArchive(input, ZipArchiveMode.Read); using var stream = archive.GetEntry(name)!.Open(); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }
    private static byte[] Model(Action<JsonObject>? change = null, bool skin = false)
    {
        var values = new float[] { -1, -1, 0, 1, -1, 0, 0, 1, 0 }; var binary = new byte[skin ? 96 : 36]; for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(binary.AsSpan(i * 4), values[i]);
        var json = JsonNode.Parse("""{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],"buffers":[{"byteLength":36}],"bufferViews":[{"buffer":0,"byteLength":36}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}],"materials":[{"pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]},"extensions":{"KHR_materials_unlit":{}}}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"material":0}]}]}""")!.AsObject();
        if (skin)
        {
            json["buffers"]![0]!["byteLength"] = binary.Length; json["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = 36, ["byteLength"] = 12 }); json["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = 48, ["byteLength"] = 48 });
            json["accessors"]!.AsArray().Add(new JsonObject { ["bufferView"] = 1, ["componentType"] = 5121, ["count"] = 3, ["type"] = "VEC4" }); json["accessors"]!.AsArray().Add(new JsonObject { ["bufferView"] = 2, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC4" });
            for (var i = 0; i < 3; i++) BinaryPrimitives.WriteSingleLittleEndian(binary.AsSpan(48 + i * 16), 1); json["meshes"]![0]!["primitives"]![0]!["attributes"]!["JOINTS_0"] = 1; json["meshes"]![0]!["primitives"]![0]!["attributes"]!["WEIGHTS_0"] = 2;
            json["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray(1) }); json["nodes"]![0]!["skin"] = 0; json["nodes"]![0]!["children"] = new JsonArray(1); json["nodes"]!.AsArray().Add(new JsonObject { ["translation"] = new JsonArray(.5, 0, 0) });
        }
        change?.Invoke(json); var data = Encoding.UTF8.GetBytes(json.ToJsonString()); var padded = (data.Length + 3) / 4 * 4; var result = new byte[12 + 8 + padded + 8 + binary.Length]; BinaryPrimitives.WriteUInt32LittleEndian(result, 0x46546C67); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), 2); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), result.Length); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), padded); BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), 0x4E4F534A); data.CopyTo(result, 20); result.AsSpan(20 + data.Length, padded - data.Length).Fill(32); var at = 20 + padded; BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at), binary.Length); BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at + 4), 0x004E4942); binary.CopyTo(result, at + 8); return result;
    }
}
