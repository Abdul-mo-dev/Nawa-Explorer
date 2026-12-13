using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Nawa.Documents.Tests;

public sealed class PdfRotatedExtractionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task RotationPreservesWordsAndParagraphsForNativeReadsAndExtraction(int rotation)
    {
        var path = Path.Combine(Path.GetTempPath(), "nawa-readable-rotation-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            const string text = "Nawa PDF evidence\nSecond line\nEnglish 日本語 العربية";
            var engine = new DocumentEngine(); await using var session = await engine.CreateAsync(path, "pdf", "Readable rotated text", text);
            await session.ExecuteAsync("rotate_page", new JsonObject { ["page"] = 1, ["degrees"] = rotation }); await session.SaveAsync();
            var before = await File.ReadAllBytesAsync(path); var fingerprint = SHA256.HashData(before);
            foreach (var actual in new[] { (await session.ReadAsync())["text"]!.GetValue<string>(), (await engine.ExtractAsync(path))["text"]!.GetValue<string>() })
            {
                var normalized = actual.Normalize(NormalizationForm.FormKC).Replace("\r\n", "\n", StringComparison.Ordinal);
                Assert.Contains("Nawa PDF evidence\nSecond line\n", normalized); Assert.Contains("English", normalized); Assert.Contains("日本語", normalized);
                Assert.All("العربية", character => Assert.Contains(character, normalized));
            }
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(before, new UglyToad.PdfPig.ParsingOptions { UseActualText = true });
            var page = Assert.Single(pdf.GetPages()); Assert.Equal(rotation, page.Rotation.Value); Assert.Equal(0, page.NumberOfImages);
            // This negative control identifies the horizontal-only library behavior
            // which previously split a rotated sentence into separate lines.
            if (rotation is 90 or 270) Assert.DoesNotContain("Nawa PDF evidence", ContentOrderTextExtractor.GetText(page));
            Assert.Equal(fingerprint, SHA256.HashData(await File.ReadAllBytesAsync(path)));
        }
        finally { File.Delete(path); }
    }
}
