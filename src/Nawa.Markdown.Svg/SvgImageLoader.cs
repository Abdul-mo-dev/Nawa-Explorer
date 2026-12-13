// Adapted from MarkView.Avalonia, Copyright (c) Nicolas Musset, MIT.
// Nawa compatibility adapter: one Skia 3 runtime, bounded self-contained SVGs.
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Media;
using Avalonia.Svg.Skia;
using MarkView.Avalonia.Extensions;
using MarkView.Avalonia.Rendering;

namespace MarkView.Avalonia.Svg;

public sealed partial class SvgImageLoader : IImageLoader
{
    private const int Limit = 8 * 1024 * 1024;
    public bool CanLoad(string url) => url.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase) || url.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
    public Task<IImage?> LoadAsync(string url, CancellationToken cancellationToken = default) => LoadAsync(url, DefaultResourceResolver.Instance, cancellationToken);
    public async Task<IImage?> LoadAsync(string url, IResourceResolver resources, CancellationToken cancellationToken = default)
    {
        try
        {
            byte[] bytes;
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Length > Limit * 2) throw new InvalidDataException("The SVG image exceeds the size limit.");
                var comma = url.IndexOf(','); if (comma < 0) return null;
                bytes = url[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(url[(comma + 1)..]) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(url[(comma + 1)..]));
            }
            else
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
                using var input = await resources.OpenAsync(uri, cancellationToken); if (input is null) return null;
                using var output = new MemoryStream(); var buffer = new byte[32768]; int count;
                while ((count = await input.ReadAsync(buffer, cancellationToken)) > 0) { if (output.Length + count > Limit) throw new InvalidDataException("The SVG image exceeds the size limit."); output.Write(buffer, 0, count); }
                bytes = output.ToArray();
            }
            bytes = Sanitize(bytes);
            var source = await Task.Run(() => { using var stream = new MemoryStream(bytes); return SvgSource.LoadFromStream(stream); }, cancellationToken);
            var image = new SvgImage { Source = source }; ImageExport.SetSvg(image, bytes); return image;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or XmlException or FormatException or ArgumentException) { return null; }
    }
    public static byte[] Sanitize(byte[] bytes)
    {
        if (bytes.Length > Limit) throw new InvalidDataException("The SVG image exceeds the size limit.");
        using var input = new MemoryStream(bytes);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit });
        var document = XDocument.Load(reader); var root = document.Root;
        if (root?.Name.LocalName != "svg") throw new InvalidDataException("An SVG root is required.");
        foreach (var node in root.Descendants().Where(n => n.Name.LocalName is "script" or "foreignObject").ToArray()) node.Remove();
        foreach (var node in root.DescendantsAndSelf())
        {
            foreach (var attribute in node.Attributes().ToArray())
            {
                var name = attribute.Name.LocalName; var value = attribute.Value.Trim();
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name is "base" || name is "href" && !value.StartsWith('#')) attribute.Remove();
                else if (value.Contains("url(", StringComparison.OrdinalIgnoreCase)) attribute.Value = ExternalUrl().Replace(value, "none");
            }
            if (node.Name.LocalName == "style")
            {
                if (node.Value.Contains("@import", StringComparison.OrdinalIgnoreCase) || node.Value.Contains('\\')) node.Value = "";
                else node.Value = ExternalUrl().Replace(node.Value, "none");
            }
        }
        return Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
    }
    [GeneratedRegex(@"url\(\s*['""']?(?!#)[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalUrl();
}
