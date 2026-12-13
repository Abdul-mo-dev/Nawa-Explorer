using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Offline, bounded ODT/ODP adapters producing editable modern Office copies.</summary>
public static partial class OpenDocumentImporter
{
    private static readonly XNamespace O = "urn:oasis:names:tc:opendocument:xmlns:office:1.0", T = "urn:oasis:names:tc:opendocument:xmlns:text:1.0", S = "urn:oasis:names:tc:opendocument:xmlns:style:1.0", F = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0", D = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0", G = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0", L = "http://www.w3.org/1999/xlink", Tb = "urn:oasis:names:tc:opendocument:xmlns:table:1.0", Pr = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0", Mf = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", A = "http://schemas.openxmlformats.org/drawingml/2006/main", P = "http://schemas.openxmlformats.org/presentationml/2006/main", R = ArchivePackage.RelationshipIds;
    public static bool Supports(string sourceName) => Path.GetExtension(sourceName).ToLowerInvariant() is ".odt" or ".ott" or ".odp" or ".otp";
    public static LegacyOfficeImport Convert(byte[] bytes, string sourceName, CancellationToken cancellationToken = default)
    {
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("OpenDocument imports are limited to 64 MB.");
        var extension = Path.GetExtension(sourceName).ToLowerInvariant(); if (!Supports(sourceName)) throw new ArgumentException("Choose an ODT, OTT, ODP or OTP document.");
        var word = extension is ".odt" or ".ott"; LegacyOfficeImporter.ValidateSource(bytes, extension, cancellationToken);
        var context = new Context(bytes, word, extension, cancellationToken); var title = Path.GetFileNameWithoutExtension(EmailReader.SafeFileName(sourceName, 0));
        var output = word ? ConvertWord(context, title) : ConvertSlides(context, title);
        if (output.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The imported modern document exceeds 64 MB.");
        var warnings = new List<string> { "Imported an editable modern copy using the native .NET OpenDocument adapter. The source is unchanged; save this copy under its modern extension.", "OpenDocument conversion preserves supported text, formatting, lists, geometry, simple tables and embedded pictures. It rebuilds the document; compare the result with the source before sharing." };
        warnings.AddRange(context.Dropped.OrderBy(x => x.Key).Select(x => $"Not imported: {x.Key} ({x.Value})."));
        var target = word ? ".docx" : ".pptx";
        return new(output, sourceName, extension, word ? "docs" : "slides", target, title + target, System.Convert.ToHexStringLower(SHA256.HashData(bytes)), warnings);
    }
    private sealed record Inline(string Text, Dictionary<XName, string> Style, string? Link = null, XElement? Image = null);
    private sealed record Image(byte[] Bytes, string Extension, string Mime, long Width, long Height);
    private sealed class Context
    {
        internal readonly Dictionary<string, byte[]> Parts;
        internal readonly XDocument Content, Styles;
        internal readonly XElement Body;
        internal readonly CancellationToken Cancellation;
        internal readonly Dictionary<string, int> Dropped = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> styleDefinitions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> defaultStyles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> fonts = new(StringComparer.Ordinal);
        private int characters, blocks, images;
        private long imageBytes;
        internal Context(byte[] bytes, bool word, string extension, CancellationToken ct)
        {
            Cancellation = ct; ct.ThrowIfCancellationRequested(); Parts = SpreadsheetImportService.ReadBoundedArchive(bytes, true, path => path is "styles.xml" or "meta.xml" || path.StartsWith("Pictures/", StringComparison.Ordinal));
            var expected = word ? "application/vnd.oasis.opendocument.text" : "application/vnd.oasis.opendocument.presentation"; if (extension is ".ott" or ".otp") expected += "-template";
            var manifest = SpreadsheetImportService.ParseXml(Parts["META-INF/manifest.xml"]);
            if (manifest.Root?.Elements(Mf + "file-entry").FirstOrDefault(x => (string?)x.Attribute(Mf + "full-path") == "/")?.Attribute(Mf + "media-type")?.Value != expected) throw new InvalidDataException("The OpenDocument manifest has inconsistent type metadata.");
            Content = SpreadsheetImportService.ParseXml(Parts["content.xml"]); Styles = Parts.TryGetValue("styles.xml", out var styles) ? SpreadsheetImportService.ParseXml(styles) : new XDocument(new XElement(O + "document-styles"));
            if (Content.Root?.Name != O + "document-content" || Styles.Root?.Name != O + "document-styles") throw new InvalidDataException("The OpenDocument XML roots do not identify content and styles documents.");
            Body = Content.Root?.Element(O + "body")?.Element(O + (word ? "text" : "presentation")) ?? throw new InvalidDataException("The OpenDocument body does not match its document type.");
            foreach (var document in new[] { Styles, Content })
            {
                foreach (var definition in document.Descendants(S + "style")) { var name = (string?)definition.Attribute(S + "name"); var family = (string?)definition.Attribute(S + "family"); if (name is not null && family is not null) styleDefinitions[family + ":" + name] = definition; }
                foreach (var definition in document.Descendants(S + "default-style")) if ((string?)definition.Attribute(S + "family") is { } family) defaultStyles[family] = definition;
                foreach (var font in document.Descendants(S + "font-face")) if ((string?)font.Attribute(S + "name") is { } name && (string?)font.Attribute(G + "font-family") is { } family) fonts[name] = family.Trim('"', '\'');
            }
            foreach (var script in Content.Descendants(O + "scripts")) if (script.HasElements) Drop("scripts and macros");
            if (Styles.Descendants(S + "header").Any() || Styles.Descendants(S + "footer").Any()) Drop("headers and footers");
        }
        internal void CheckBlock() { Cancellation.ThrowIfCancellationRequested(); if (++blocks > 10_000) throw new DocumentOperationException("IMPORT_LIMIT", "The OpenDocument contains more than 10,000 editable blocks."); }
        internal void Drop(string what) => Dropped[what] = Dropped.GetValueOrDefault(what) + 1;
        internal Dictionary<XName, string> Properties(string? name, string property, params string[] families)
        {
            var result = new Dictionary<XName, string>();
            foreach (var family in families.Reverse()) if (defaultStyles.TryGetValue(family, out var standard)) Merge(result, standard.Element(S + property));
            var chain = new List<XElement>(); var visited = new HashSet<string>();
            while (!string.IsNullOrEmpty(name) && visited.Add(name) && chain.Count < 64)
            {
                var definition = families.Select(family => styleDefinitions.GetValueOrDefault(family + ":" + name)).FirstOrDefault(x => x is not null); if (definition is null) break;
                chain.Add(definition); name = (string?)definition.Attribute(S + "parent-style-name");
            }
            foreach (var definition in chain.AsEnumerable().Reverse()) Merge(result, definition.Element(S + property));
            if (result.TryGetValue(S + "font-name", out var font)) result[S + "font-name"] = fonts.GetValueOrDefault(font, font);
            return result;
        }
        private static void Merge(Dictionary<XName, string> target, XElement? source) { if (source is not null) foreach (var attribute in source.Attributes()) if (!attribute.IsNamespaceDeclaration) target[attribute.Name] = attribute.Value; }
        internal XElement? ListLevel(string? name, int level)
        {
            var list = Content.Descendants(T + "list-style").Concat(Styles.Descendants(T + "list-style")).FirstOrDefault(x => (string?)x.Attribute(S + "name") == name);
            return list?.Elements().FirstOrDefault(x => (int?)x.Attribute(T + "level") == level);
        }
        internal XElement? PageLayout
        {
            get
            {
                var master = Styles.Descendants(S + "master-page").FirstOrDefault(); var name = (string?)master?.Attribute(S + "page-layout-name");
                return Styles.Descendants(S + "page-layout").FirstOrDefault(x => name is null || (string?)x.Attribute(S + "name") == name)?.Element(S + "page-layout-properties");
            }
        }
        internal IReadOnlyList<Inline> Runs(XElement paragraph)
        {
            var result = new List<Inline>(); var inherited = Properties((string?)paragraph.Attribute(T + "style-name"), "text-properties", "paragraph", "text", "presentation", "graphic");
            void Push(string text, Dictionary<XName, string> properties, string? link)
            {
                if (text.Length == 0) return; if ((characters += text.Length) > 2_000_000) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument text exceeds 2 million characters."); result.Add(new(text, properties, link));
            }
            void Walk(IEnumerable<XNode> nodes, Dictionary<XName, string> properties, string? link, int depth)
            {
                if (depth > 64) throw new InvalidDataException("OpenDocument inline nesting exceeds 64 levels.");
                foreach (var node in nodes)
                {
                    Cancellation.ThrowIfCancellationRequested(); if (node is XText text) { Push(text.Value, properties, link); continue; } if (node is not XElement element) continue;
                    if (element.Name == T + "span") { var merged = new Dictionary<XName, string>(properties); foreach (var pair in Properties((string?)element.Attribute(T + "style-name"), "text-properties", "text", "paragraph")) merged[pair.Key] = pair.Value; Walk(element.Nodes(), merged, link, depth + 1); }
                    else if (element.Name == T + "a") { var href = (string?)element.Attribute(L + "href"); Walk(element.Nodes(), properties, ValidLink(href) ? href : link, depth + 1); }
                    else if (element.Name == T + "s") Push(new string(' ', Repeat(element, T + "c", 1000)), properties, link);
                    else if (element.Name == T + "tab") Push("\t", properties, link);
                    else if (element.Name == T + "line-break") Push("\n", properties, link);
                    else if (element.Name == T + "note") Drop("footnotes and endnotes");
                    else if (element.Name == O + "annotation") Drop("comments");
                    else if (element.Name == D + "frame" && element.Descendants(D + "image").Any()) result.Add(new("", properties, link, element));
                    else if (element.Name == D + "frame") { Drop("inline frame layout"); Walk(element.Nodes(), properties, link, depth + 1); }
                    else if (element.Name == D + "object" || element.Name.NamespaceName.Contains("MathML", StringComparison.Ordinal)) Drop("embedded objects and equations");
                    else if (element.Name.Namespace == T && element.Name.LocalName is "bookmark" or "bookmark-start" or "bookmark-end" or "soft-page-break" or "reference-mark" or "reference-mark-start" or "reference-mark-end") { }
                    else Walk(element.Nodes(), properties, link, depth + 1);
                }
            }
            Walk(paragraph.Nodes(), inherited, null, 0); return result;
        }
        internal Image? ReadImage(XElement frame)
        {
            Cancellation.ThrowIfCancellationRequested(); if (++images > 1000) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument imports contain at most 1000 image references.");
            var image = frame.DescendantsAndSelf(D + "image").FirstOrDefault(); if (image is null) return null;
            byte[]? bytes = null; var href = (string?)image.Attribute(L + "href"); var data = image.Element(O + "binary-data")?.Value;
            if (!string.IsNullOrWhiteSpace(data))
            {
                if (data.Length > 24 * 1024 * 1024) throw new DocumentOperationException("IMPORT_LIMIT", "An embedded OpenDocument image exceeds 16 MB.");
                try { bytes = System.Convert.FromBase64String(data); } catch (FormatException) { Drop("invalid images"); return null; }
            }
            else if (!string.IsNullOrWhiteSpace(href))
            {
                var normalized = Uri.UnescapeDataString(href); while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
                if (normalized.Contains(':') || normalized.StartsWith('/') || normalized.Contains('\\') || normalized.Split('/').Any(x => x == "..")) { Drop("external images"); return null; }
                Parts.TryGetValue(normalized, out bytes);
            }
            if (bytes is null || bytes.Length == 0) { Drop("missing images"); return null; }
            if (bytes.Length > 16 * 1024 * 1024 || (imageBytes += bytes.Length) > 64 * 1024 * 1024) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument images exceed the 16 MB individual or 64 MB total budget.");
            try
            {
                var descriptor = new ImageDocumentFormat().Read(bytes).Structure; var format = descriptor.Text("format");
                if (format is not ("png" or "jpeg" or "gif" or "bmp")) { Drop("unsupported image encodings"); return null; }
                var width = Length((string?)frame.Attribute(G + "width")) ?? descriptor.Int("width") * 9525L; var height = Length((string?)frame.Attribute(G + "height")) ?? descriptor.Int("height") * 9525L;
                if (width <= 0 || height <= 0 || width > 91440000 || height > 91440000) { Drop("invalid image geometry"); return null; }
                return new(bytes, format == "jpeg" ? "jpg" : format, "image/" + format, width, height);
            }
            catch (InvalidDataException) { Drop("invalid images"); return null; }
        }
    }
    private static bool ValidLink(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "ftp";
    private static int Repeat(XElement element, XName name, int maximum)
    {
        var raw = (string?)element.Attribute(name); if (raw is null) return 1;
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < 1 || result > maximum) throw new DocumentOperationException("IMPORT_LIMIT", "An OpenDocument repeat or span exceeds its import budget."); return result;
    }
    private static long? Length(string? value)
    {
        if (value is null) return null;
        var match = Regex.Match(value.Trim(), @"^([+-]?(?:\d+(?:\.\d*)?|\.\d+))(cm|mm|in|pt|pc|px)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return null;
        var multiplier = match.Groups[2].Value switch { "cm" => 360000d, "mm" => 36000d, "in" => 914400d, "pt" => 12700d, "pc" => 152400d, _ => 9525d }; var emu = number * multiplier;
        return emu is >= -914400000 and <= 914400000 ? (long)Math.Round(emu) : null;
    }
    private static string? Color(string? value) => value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF".AsSpan()) < 0 ? value[1..].ToUpperInvariant() : null;
    private static string? Property(Dictionary<XName, string> properties, XName name) => properties.GetValueOrDefault(name);
    private static long Twips(long emu) => (long)Math.Round(emu / 635d);
    private static string Invariant(double number) => number.ToString(CultureInfo.InvariantCulture);
}
