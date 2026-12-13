using System.Text.Json;

namespace Nawa.Distribution;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help")
            {
                Console.WriteLine("Nawa.Distribution stage --publish <directory> --out <new-directory> --icon <Nawa.ico> --identity <name> --publisher <certificate-subject> --publisher-name <display-name> --version <1.1.0.0> --arch <x64|arm64> [--updates <https-directory/>]");
                Console.WriteLine("Nawa.Distribution activate-ocr --family <installed-package-family> --report <new-report.json>");
                return 0;
            }
            var options = Parse(args.Skip(1).ToArray());
            string Required(string name) => options.TryGetValue(name, out var value) && value.Length > 0 ? value : throw new ArgumentException("Missing --" + name);
            if (args[0] == "activate-ocr")
            {
                RejectUnknown(options, ["family", "report"]);
                await WindowsAcceptance.RunOcrAsync(Required("family"), Required("report")); return 0;
            }
            if (args[0] != "stage") throw new ArgumentException("Unknown distribution command.");
            RejectUnknown(options, ["publish", "out", "icon", "identity", "publisher", "publisher-name", "version", "arch", "updates"]);
            var description = new PackageDescription(Required("identity"), Required("publisher"), Required("publisher-name"), Required("version"), Required("arch"),
                options.TryGetValue("updates", out var updates) ? new Uri(updates, UriKind.Absolute) : null);
            await PackageStager.StageAsync(description, Required("publish"), Required("out"), Required("icon"));
            Console.WriteLine(JsonSerializer.Serialize(new { status = "staged", directory = Path.GetFullPath(Required("out")), package = description.PackageFileName, updateFeed = description.UpdateBaseUri is null ? null : description.FeedFileName, signed = false }));
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }
    private static Dictionary<string, string> Parse(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 == args.Length || !result.TryAdd(args[i][2..], args[i + 1])) throw new ArgumentException("Options must be unique --name value pairs.");
        return result;
    }
    private static void RejectUnknown(Dictionary<string, string> options, string[] allowed)
    {
        foreach (var key in options.Keys) if (!allowed.Contains(key, StringComparer.Ordinal)) throw new ArgumentException("Unknown option --" + key);
    }
}
