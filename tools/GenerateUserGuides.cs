#!/usr/bin/env dotnet
#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property RestorePackagesWithLockFile=false
#:property UseSharedCompilation=false
#:property PublishAot=false

// Generate the complete EN/JA/AR manuals from the in-app guide topics.
// Dependency-free .NET 10 file-based application; no project/solution change.
// Run from the standalone directory:
//   dotnet run --file tools/GenerateUserGuides.cs
//   dotnet run --file tools/GenerateUserGuides.cs -- --check
// An absolute --file path also works from another working directory.
// Topic order comes from GuideService.cs. Edit content/guide, then regenerate.
// --check validates translations, links, headings/fences and exact output bytes.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

return UserGuides.Run(args);

internal static class UserGuides
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, ".."));
    private static readonly string[] Languages = ["en", "ja", "ar"];
    private static readonly Dictionary<string, (string Title, string Contents, string Introduction)> Copy = new(StringComparer.Ordinal)
    {
        ["en"] = (
            "Nawa user guide — native C# edition",
            "Contents",
            "This complete manual contains all 26 English topics from Nawa's in-app " +
            "guide. Start with [Install and run](#install) for source builds and the " +
            "portable distribution, [Getting started](#getting-started) for daily use, " +
            "or [CLI and automation](#cli) for command-line workflows. The documented " +
            "features and limits describe the standalone .NET / Avalonia application."),
        ["ja"] = (
            "Nawa ユーザーガイド — ネイティブ C# 版",
            "目次",
            "この完全版には Nawa のアプリ内ガイドの日本語 26 トピックを収録しています。" +
            "ソースのビルドとポータブル配布は[インストールと起動](#install)、" +
            "日常の操作は[はじめに](#getting-started)、コマンドライン操作は" +
            "[CLI と自動化](#cli)から参照してください。機能と制限は独立した " +
            ".NET／Avalonia アプリケーションについて説明しています。"),
        ["ar"] = (
            "دليل مستخدم Nawa — إصدار C# الأصلي",
            "المحتويات",
            "يجمع هذا الدليل الكامل الموضوعات العربية الستة والعشرين من دليل Nawa داخل " +
            "التطبيق. ابدأ بـ[التثبيت والتشغيل](#install) لبناء المصدر والتوزيعة المحمولة، " +
            "أو [البدء](#getting-started) للاستخدام اليومي، أو [سطر الأوامر والأتمتة](#cli) " +
            "للعمل من الطرفية. تصف الميزات والحدود تطبيق .NET / Avalonia المستقل.")
    };
    private static readonly Regex Heading = Pattern(@"^( {0,3})(#{1,6})[ \t]+(.+?)\s*$");
    private static readonly Regex Fence = Pattern(@"^ {0,3}(`{3,}|~{3,})(.*)$");
    private static readonly Regex Link = Pattern(@"(!?\[[^\]\n]*\]\()(<[^>\n]+>|[^\s)]+)([^)\n]*\))");
    private static readonly Regex InlineCode = Pattern(@"(?<!`)(`+)(?!`)(.*?)\1(?!`)");
    private static readonly Regex Scheme = Pattern(@"^[a-zA-Z][a-zA-Z0-9+.-]*:");

    internal static int Run(string[] arguments)
    {
        try
        {
            if (arguments.Length == 1 && arguments[0] is "--help" or "-h")
            {
                Console.WriteLine("Generate complete EN/JA/AR Nawa manuals from content/guide in GuideService order.\n\n" +
                    "dotnet run --file tools/GenerateUserGuides.cs\n" +
                    "dotnet run --file tools/GenerateUserGuides.cs -- --check\n\n" +
                    "--check validates without changing files and fails for missing/stale output.\n" +
                    "Requires only the .NET 10 SDK; no project, external package or other runtime.");
                return 0;
            }
            if (arguments.Any(argument => argument != "--check") || arguments.Length > 1)
                throw new ArgumentException("Use --check, --help, or no arguments.");
            var check = arguments.Length == 1;
            var order = TopicOrder();
            // Render/validate every language before writing any of the outputs.
            var rendered = Languages.Select(language => (Language: language, Manual: Render(language, order))).ToArray();
            var links = 0; var fences = 0; var stale = new List<string>();
            foreach (var item in rendered)
            {
                var path = Path.Combine(Root, "docs", $"USER-GUIDE.{item.Language}.md");
                var bytes = Utf8.GetBytes(item.Manual.Content);
                links += item.Manual.Links; fences += item.Manual.Fences;
                if (check)
                {
                    if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) stale.Add(Relative(path));
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, bytes);
                }
                Console.WriteLine($"{(check ? "Checked" : "Generated")} {Relative(path)}: {order.Length} topics, {item.Manual.Links} links, {item.Manual.Fences} code blocks");
            }
            if (stale.Count != 0) throw new InvalidDataException("Generated guides are missing or stale: " + string.Join(", ", stale));
            Console.WriteLine($"Validated {order.Length * Languages.Length} source topics, {links} links and {fences} code blocks; 3 complete manuals.");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("Guide generation failed: " + error.Message);
            return 1;
        }
    }

    private static string[] TopicOrder()
    {
        var source = ReadText(Path.Combine(Root, "src", "Nawa.Core", "Guide", "GuideService.cs"));
        var match = Regex.Match(source, @"\bTopicOrder\s*=\s*\[(.*?)\];", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("Cannot read TopicOrder from GuideService.cs");
        var order = Regex.Matches(match.Groups[1].Value, "\"([a-z][a-z-]+)\"", RegexOptions.CultureInvariant).Select(value => value.Groups[1].Value).ToArray();
        if (order.Length == 0 || order.Distinct(StringComparer.Ordinal).Count() != order.Length)
            throw new InvalidDataException("TopicOrder is empty or contains duplicates");
        return order;
    }

    private static string Slug(string text)
    {
        text = Regex.Replace(text, "<[^>]*>", "", RegexOptions.CultureInvariant).Trim().ToLowerInvariant();
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value is '-' or '_' or ' ' || category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber)
                result.Append(rune.ToString());
        }
        return result.ToString().Replace(' ', '-');
    }

    private static Topic ReadTopic(string topicId, string language)
    {
        var path = Path.Combine(Root, "content", "guide", $"{topicId}.{language}.md");
        if (!File.Exists(path)) throw new InvalidDataException("Missing translation: " + Relative(path));
        // Preserve line endings in each line, while normalizing a Windows checkout
        // to deterministic LF output, just as text-mode reading did previously.
        var lines = Regex.Matches(ReadText(path), @".*?(?:[\n\v\f\x1c-\x1e\x85\u2028\u2029]|\z)", RegexOptions.Singleline | RegexOptions.CultureInvariant)
            .Select(match => match.Value).Where(line => line.Length > 0).ToArray();
        var codeLines = new HashSet<int>(); var headings = new SortedDictionary<int, string>();
        var fragments = new Dictionary<string, string>(StringComparer.Ordinal); var duplicates = new Dictionary<string, int>(StringComparer.Ordinal);
        var titles = new List<string>(); var fenceCharacter = '\0'; var fenceLength = 0; var fenceStart = 0; var blocks = 0; var section = 0;
        for (var number = 0; number < lines.Length; number++)
        {
            var line = lines[number];
            if (fenceCharacter != '\0')
            {
                codeLines.Add(number);
                if (Regex.IsMatch(line, @"\A {0,3}" + Regex.Escape(fenceCharacter.ToString()) + "{" + fenceLength.ToString(CultureInfo.InvariantCulture) + @",}\s*\z", RegexOptions.CultureInvariant)) fenceCharacter = '\0';
                continue;
            }
            var fence = Fence.Match(line);
            if (fence.Success)
            {
                codeLines.Add(number); fenceCharacter = fence.Groups[1].Value[0]; fenceLength = fence.Groups[1].Length; fenceStart = number + 1; blocks++;
                continue;
            }
            var heading = Heading.Match(line);
            if (!heading.Success) continue;
            var level = heading.Groups[2].Length;
            if (level == 6) throw new InvalidDataException($"{Path.GetFileName(path)}:{number + 1}: cannot nest a level-six heading");
            var title = Regex.Replace(heading.Groups[3].Value, @"[ \t]+#+$", "", RegexOptions.CultureInvariant).Trim();
            string anchor;
            if (level == 1) { titles.Add(title); anchor = topicId; }
            else { section++; anchor = topicId + "-section-" + section.ToString(CultureInfo.InvariantCulture); }
            var baseSlug = Slug(title); var duplicate = duplicates.GetValueOrDefault(baseSlug); duplicates[baseSlug] = duplicate + 1;
            var sourceSlug = baseSlug + (duplicate > 0 ? "-" + duplicate.ToString(CultureInfo.InvariantCulture) : "");
            fragments[sourceSlug] = anchor; headings[number] = anchor;
        }
        if (fenceCharacter != '\0') throw new InvalidDataException($"{Path.GetFileName(path)}:{fenceStart}: unclosed code fence");
        if (titles.Count != 1) throw new InvalidDataException($"{Path.GetFileName(path)}: expected one topic title, found {titles.Count}");
        if (headings.Count == 0 || headings.First().Value != topicId) throw new InvalidDataException($"{Path.GetFileName(path)}: first heading must be the topic title");
        return new(topicId, path, language, lines, codeLines, titles[0], headings, fragments, blocks);
    }

    private static string OutsideInlineCode(string line, Func<string, string> rewrite)
    {
        var output = new StringBuilder(); var end = 0;
        foreach (Match match in InlineCode.Matches(line))
        { output.Append(rewrite(line[end..match.Index])); output.Append(match.Value); end = match.Index + match.Length; }
        output.Append(rewrite(line[end..])); return output.ToString();
    }

    private static string ResolveLink(string target, Topic current, Dictionary<string, Topic> topics, int line)
    {
        if (target.StartsWith('<')) target = target[1..];
        if (target.EndsWith('>')) target = target[..^1];
        if (target.StartsWith("help://", StringComparison.Ordinal)) target = target["help://".Length..];
        else if (Scheme.IsMatch(target) || target.StartsWith("//", StringComparison.Ordinal)) return target;
        var split = target.IndexOf('#'); var path = split < 0 ? target : target[..split]; var fragment = split < 0 ? "" : target[(split + 1)..];
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        var languageSuffix = $".{current.Language}.md";
        if (path.EndsWith(languageSuffix, StringComparison.Ordinal)) path = path[..^languageSuffix.Length];
        if (path.EndsWith(".md", StringComparison.Ordinal)) path = path[..^3];
        if (!topics.TryGetValue(path.Length == 0 ? current.Id : path, out var destination))
            throw new InvalidDataException($"{Path.GetFileName(current.Path)}:{line}: unknown local link '{target}'");
        if (fragment.Length == 0) return "#" + destination.Id;
        if (!destination.Fragments.TryGetValue(Uri.UnescapeDataString(fragment), out var anchor))
            throw new InvalidDataException($"{Path.GetFileName(current.Path)}:{line}: unknown heading fragment '{target}'");
        return "#" + anchor;
    }

    private static Manual Render(string language, string[] order)
    {
        var ordered = order.Select(id => ReadTopic(id, language)).ToArray();
        var topics = ordered.ToDictionary(topic => topic.Id, StringComparer.Ordinal);
        var actual = Directory.EnumerateFiles(Path.Combine(Root, "content", "guide"), $"*.{language}.md").Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var expected = ordered.Select(topic => Path.GetFileName(topic.Path)).ToHashSet(StringComparer.Ordinal);
        if (!actual.SetEquals(expected))
            throw new InvalidDataException($"{language}: topic files and GuideService order differ: " + string.Join(", ", actual.Except(expected).Concat(expected.Except(actual)).Order(StringComparer.Ordinal)));
        var copy = Copy[language]; var output = new StringBuilder();
        output.Append($"# {copy.Title}\n\n{copy.Introduction}\n\n## {copy.Contents}\n\n");
        for (var index = 0; index < ordered.Length; index++) output.Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append($". [{ordered[index].Title}](#{ordered[index].Id})\n");
        output.Append('\n'); var links = 0; var allAnchors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var topic in ordered)
        {
            for (var number = 0; number < topic.Lines.Length; number++)
            {
                var line = topic.Lines[number];
                if (topic.CodeLines.Contains(number)) { output.Append(line); continue; }
                if (topic.Headings.TryGetValue(number, out var anchor))
                {
                    if (!allAnchors.Add(anchor)) throw new InvalidDataException("Duplicate generated anchor " + anchor);
                    output.Append($"<a id=\"{anchor}\"></a>\n\n");
                    line = Regex.Replace(line, @"^( {0,3})(#{1,6})([ \t]+)", match => match.Groups[1].Value + "#" + match.Groups[2].Value + match.Groups[3].Value, RegexOptions.CultureInvariant);
                }
                output.Append(OutsideInlineCode(line, part => Link.Replace(part, match =>
                {
                    links++;
                    return match.Groups[1].Value + ResolveLink(match.Groups[2].Value, topic, topics, number + 1) + match.Groups[3].Value;
                })));
            }
            if (output.Length > 0 && output[^1] != '\n') output.Append('\n');
            output.Append('\n');
        }
        var result = output.ToString().TrimEnd() + "\n";
        foreach (Match match in Link.Matches(result))
        {
            var target = match.Groups[2].Value;
            if (target.StartsWith('#') && !allAnchors.Contains(target[1..])) throw new InvalidDataException($"{language}: missing generated anchor {target}");
        }
        return new(result, links, ordered.Sum(topic => topic.FenceBlocks));
    }

    private static string ReadText(string path) => File.ReadAllText(path, Utf8).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    private static string Relative(string path) => Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');
    private static Regex Pattern(string expression) => new(expression, RegexOptions.CultureInvariant);
    private static string SourcePath([CallerFilePath] string path = "") => path;
    private sealed record Manual(string Content, int Links, int Fences);
    private sealed record Topic(string Id, string Path, string Language, string[] Lines, HashSet<int> CodeLines, string Title,
        SortedDictionary<int, string> Headings, Dictionary<string, string> Fragments, int FenceBlocks);
}
