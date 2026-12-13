using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Nawa.Desktop.Controls;

/// <summary>Builds a bounded document preview with a restrictive CSP and no native API bridge.</summary>
public static class HtmlPreviewPolicy
{
    // The Windows native adapter accepts a bounded HTML string. Fail visibly rather than silently
    // dropping images or asking the browser to load a file origin outside the document's folder.
    public const int MaximumPreviewBytes = 2_000_000;
    public const int MaximumAssetBytes = 12 * 1024 * 1024;
    private static readonly TimeSpan RegexDeadline = TimeSpan.FromMilliseconds(250);

    public static string Prepare(string source, string? directory, bool scripts, bool remote, string? previewId = null, bool elementSelection = false)
    {
        if (source.Length > MaximumPreviewBytes) throw new InvalidDataException("HTML preview is limited to 2 MB including embedded local assets. The complete source remains editable.");
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128, OptionReadEncoding = false }; document.LoadHtml(source);
        if (document.DocumentNode.Descendants().Take(50_001).Count() > 50_000) throw new InvalidDataException("HTML preview contains too many elements.");
        foreach (var node in document.DocumentNode.Descendants().Where(item => item.NodeType == HtmlNodeType.Element))
        {
            node.Attributes.Remove("data-nawa-source-start");
            if (elementSelection && node.StreamPosition >= 0) node.SetAttributeValue("data-nawa-source-start", node.StreamPosition.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        var html = document.DocumentNode.SelectSingleNode("//html");
        if (html is null)
        {
            html = document.CreateElement("html"); var body = document.CreateElement("body");
            // HtmlAgilityPack's AppendChild does not detach an existing child. Remove first;
            // otherwise a fragment can remain in two collections and corrupt XPath traversal.
            foreach (var node in document.DocumentNode.ChildNodes.ToArray()) { node.Remove(); body.AppendChild(node); }
            html.AppendChild(body); document.DocumentNode.AppendChild(html);
        }
        var head = html.SelectSingleNode("head"); if (head is null) { head = document.CreateElement("head"); html.PrependChild(head); }
        // A document cannot replace the preview's policy, choose a new asset base, or refresh itself.
        foreach (var node in document.DocumentNode.SelectNodes("//base|//meta[translate(@http-equiv,'ABCDEFGHIJKLMNOPQRSTUVWXYZ','abcdefghijklmnopqrstuvwxyz')='refresh']|//meta[translate(@http-equiv,'ABCDEFGHIJKLMNOPQRSTUVWXYZ','abcdefghijklmnopqrstuvwxyz')='content-security-policy']|//iframe|//frame|//object|//embed")?.ToArray() ?? []) node.Remove();
        // An unsaved source document has no asset directory. Never infer the process working
        // directory or another open document's folder as a filesystem grant for its markup.
        var root = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory); var budget = new AssetBudget(root);
        foreach (var node in document.DocumentNode.SelectNodes("//img[@src]|//script[@src]|//link[@href]|//source[@src]|//video[@poster]")?.ToArray() ?? [])
        {
            var attribute = node.Name switch { "link" => "href", "video" => "poster", _ => "src" };
            var address = HtmlEntity.DeEntitize(node.GetAttributeValue(attribute, ""));
            if (IsExternal(address)) continue;
            var path = ResolveLocalFile(root, address); if (path is null) { node.Attributes.Remove(attribute); continue; }
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (node.Name is "img" or "source" or "video" && ImageMime(extension) is { } imageMime)
                node.SetAttributeValue(attribute, DataUri(path, imageMime, budget));
            else if (node.Name == "link" && extension == ".css" && node.GetAttributeValue("rel", "").Equals("stylesheet", StringComparison.OrdinalIgnoreCase))
            {
                // A data stylesheet cannot terminate a <style> element or inject markup into the page.
                var css = Encoding.UTF8.GetString(ReadAsset(path, budget));
                css = RewriteCss(css, root, Path.GetDirectoryName(path)!, budget);
                node.SetAttributeValue(attribute, "data:text/css;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(css)));
            }
            else if (node.Name == "script" && scripts && extension is ".js" or ".mjs") node.SetAttributeValue(attribute, DataUri(path, "text/javascript", budget));
            else node.Attributes.Remove(attribute);
        }
        // srcset can otherwise select a local file that was never checked by the src policy.
        // The source is retained unchanged; its checked src remains the preview's fallback image.
        foreach (var node in document.DocumentNode.SelectNodes("//*[@srcset]")?.ToArray() ?? []) node.Attributes.Remove("srcset");
        foreach (var node in document.DocumentNode.SelectNodes("//style|//*[@style]")?.ToArray() ?? [])
        {
            if (node.Name == "style") node.InnerHtml = EscapeStyleEnd(RewriteCss(node.InnerHtml, root, root, budget));
            if (node.Attributes["style"] is { } style) style.Value = RewriteCss(HtmlEntity.DeEntitize(style.Value), root, root, budget);
        }
        html.SetAttributeValue("data-nawa-preview-id", previewId ?? Guid.NewGuid().ToString("N"));
        var web = remote ? " https: http:" : "";
        var csp = "default-src 'none'; base-uri 'none'; object-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; manifest-src 'none'; form-action 'none'; " +
            "style-src 'unsafe-inline' data:" + web + "; img-src data: blob:" + web + "; font-src data:" + web + "; media-src data: blob:" + web + "; " +
            "script-src " + (scripts ? "'unsafe-inline' 'unsafe-eval' data: blob:" + web : "'none'") + "; connect-src " + (remote ? "https: http: wss: ws:" : "'none'") + ";";
        var meta = document.CreateElement("meta"); meta.SetAttributeValue("http-equiv", "Content-Security-Policy"); meta.SetAttributeValue("content", csp); head.PrependChild(meta);
        var referrer = document.CreateElement("meta"); referrer.SetAttributeValue("name", "referrer"); referrer.SetAttributeValue("content", "no-referrer"); head.AppendChild(referrer);
        head.Remove(); html.PrependChild(head);
        var prepared = "<!DOCTYPE html>\n" + html.OuterHtml;
        if (Encoding.UTF8.GetByteCount(prepared) > MaximumPreviewBytes) throw new InvalidDataException("HTML preview is limited to 2 MB including embedded local assets. Reduce preview assets or use an external browser; the source has not changed.");
        return prepared;
    }

    public static string? ResolveLocalFile(string? directory, string address)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(address) || address.Length > 16_384 || address.StartsWith("//", StringComparison.Ordinal) || address.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)); string path;
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                if (!uri.IsFile || uri.IsUnc || uri.Host.Length > 0 && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return null;
                path = uri.LocalPath;
            }
            else path = Path.Combine(root, Uri.UnescapeDataString(address.Split('?', '#')[0]));
            path = Path.GetFullPath(path); var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path)) return null;
            var info = new FileInfo(path); if (info.Length > MaximumAssetBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) return null;
            for (var parent = info.Directory; parent is not null; parent = parent.Parent)
            {
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0 || parent.LinkTarget is not null) return null;
                if (string.Equals(parent.FullName, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return path;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static string RewriteCss(string css, string? root, string? cssDirectory, AssetBudget budget)
    {
        // CSS imports are deliberately not followed: they can form recursive or unbounded fetches.
        // A direct external <link rel=stylesheet> can be enabled with remote content instead.
        css = Regex.Replace(css, @"@import\s+[^;\r\n]*;", "", RegexOptions.IgnoreCase, RegexDeadline);
        return Regex.Replace(css, "url\\(\\s*(?<quote>['\"]?)(?<address>[^\\)\\r\\n]*?)\\k<quote>\\s*\\)", match =>
        {
            var address = match.Groups["address"].Value.Trim().Trim('\'', '"');
            if (address.StartsWith('#') || IsExternal(address)) return match.Value;
            // Escaped CSS URLs are not decoded into filesystem paths: only literal, confined URLs load.
            if (root is null || cssDirectory is null || address.Contains('\\')) return "url(\"data:,\")";
            var local = Path.IsPathRooted(address) || Uri.TryCreate(address, UriKind.Absolute, out _) ? address : Path.Combine(cssDirectory, Uri.UnescapeDataString(address.Split('?', '#')[0]));
            var path = ResolveLocalFile(root, local); if (path is null) return "url(\"data:,\")";
            var extension = Path.GetExtension(path).ToLowerInvariant();
            var mime = ImageMime(extension) ?? extension switch { ".woff" => "font/woff", ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".otf" => "font/otf", _ => null };
            return mime is null ? "url(\"data:,\")" : "url(\"" + DataUri(path, mime, budget) + "\")";
        }, RegexOptions.IgnoreCase, RegexDeadline);
    }
    private static bool IsExternal(string address) => address.StartsWith("//", StringComparison.Ordinal) ||
        Uri.TryCreate(address, UriKind.Absolute, out var absolute) && !absolute.IsFile;
    private static string? ImageMime(string extension) => extension switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".svg" => "image/svg+xml", ".bmp" => "image/bmp", _ => null };
    private static string EscapeStyleEnd(string css) => Regex.Replace(css, "</style", "<\\/style", RegexOptions.IgnoreCase, RegexDeadline);
    private static string DataUri(string path, string mime, AssetBudget budget) => "data:" + mime + ";base64," + Convert.ToBase64String(ReadAsset(path, budget));
    private static byte[] ReadAsset(string path, AssetBudget budget)
    {
        if (++budget.Count > 128) throw new InvalidDataException("HTML preview supports at most 128 local asset references.");
        // Recheck links immediately around the bounded file read, including a replaced parent folder.
        if (ResolveLocalFile(budget.Root, path) is null) throw new IOException("A local preview asset changed while it was being read.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > MaximumAssetBytes || length + budget.Bytes > MaximumPreviewBytes) throw new InvalidDataException("HTML preview assets exceed the 2 MB preview limit. The complete source remains editable.");
        var bytes = new byte[checked((int)length)]; stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || ResolveLocalFile(budget.Root, path) is null) throw new IOException("A local preview asset changed while it was being read.");
        budget.Bytes += bytes.Length; return bytes;
    }
    private sealed class AssetBudget(string? root) { public string? Root { get; } = root; public int Count; public long Bytes; }
}
