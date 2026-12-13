using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Nawa.Licensing;

namespace Nawa.ApprovalAdmin;

internal static class Program
{
    private const string Help = """
        Nawa offline approval administrator — native C#

        issue --request PC.nawa-request --licensee "Owner / PC" --out PC.nawa-license
              [--expires yyyy-MM-dd|ISO-with-timezone] [--allow-software]
        list
        backup --out encrypted-backup.pem
        restore --from encrypted-backup.pem

        All commands accept --admin-dir PATH. The default is
        %LOCALAPPDATA%\Nawa-License-Authority, using the existing administrator's
        current-user DPAPI-protected issuer-private.dpapi. Run on Windows as that
        account. No new authority is created, and existing files are not replaced.

        Backup/restore prompt for a hidden password in an interactive console.
        Private keys and their backups must remain outside source/distribution
        folders. Restore accepts only an encrypted PKCS#8 PEM matching this build.
        No Node.js, npm, PowerShell subprocess or network service is needed.
        """;

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(Help); return 0; }
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The existing approval administrator key store requires Windows and its original administrator account.");
            var command = args[0];
            var allowed = command switch
            {
                "issue" => new[] { "request", "licensee", "out", "expires", "admin-dir", "allow-software" },
                "backup" => ["out", "admin-dir"],
                "restore" => ["from", "admin-dir"],
                "list" => ["admin-dir"],
                _ => throw new ArgumentException("Unknown command. Use help; authority initialization is deliberately unavailable.")
            };
            var options = Parse(args.Skip(1).ToArray(), allowed);
            var issuer = new ApprovalIssuer(ApprovalAuthority.LoadEmbedded());
            var directory = options.GetValueOrDefault("admin-dir") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nawa-License-Authority");
            var forbidden = new List<string> { AppContext.BaseDirectory };
            var application = new DirectoryInfo(AppContext.BaseDirectory);
            if (application.Name.Equals("admin", StringComparison.OrdinalIgnoreCase) && application.Parent is not null) forbidden.Add(application.Parent.FullName);
            var store = new AdminKeyStore(issuer, directory, new WindowsAdminKeyProtection(), forbidden);
            if (command == "list")
            {
                var entries = store.List();
                if (entries.Count == 0) Console.WriteLine("No licenses issued.");
                else foreach (var entry in entries) Console.WriteLine(entry);
            }
            else if (command == "issue")
            {
                var result = store.Issue(Required(options, "request"), Required(options, "out"), Required(options, "licensee"), issuer.ParseExpiry(options.GetValueOrDefault("expires")), options.ContainsKey("allow-software"), message => Console.Error.WriteLine(Clean(message)));
                Console.WriteLine($"Approved {Clean(result.MachineName)} for {Clean(result.Licensee)}.\nLicense: {Path.GetFullPath(Required(options, "out"))}\nLicense ID: {result.LicenseId}\nExpiry: {result.ExpiresAt ?? "none"}");
            }
            else if (command == "backup")
            {
                var destination = Required(options, "out");
                using var password = ReadPassword("Backup password (at least 16 characters): ");
                using var confirmation = ReadPassword("Confirm password: ");
                if (!password.Value.SequenceEqual(confirmation.Value)) throw new ArgumentException("Passwords do not match.");
                store.Backup(destination, password.Value);
                Console.WriteLine("Encrypted backup saved: " + Path.GetFullPath(destination));
            }
            else
            {
                var source = Required(options, "from");
                using var password = ReadPassword("Backup password: ");
                store.Restore(source, password.Value);
                Console.WriteLine("Existing authority restored for this Windows account: " + issuer.Authority.AuthorityId);
            }
            return 0;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Nawa approval: cancelled."); return 130; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException or System.Text.Json.JsonException or CryptographicException or PlatformNotSupportedException or System.Security.SecurityException)
        { Console.Error.WriteLine("Nawa approval: " + Clean(error.Message)); return 1; }
    }

    private static Dictionary<string, string> Parse(string[] args, string[] allowed)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            if (!name.StartsWith("--", StringComparison.Ordinal) || !allowed.Contains(name[2..], StringComparer.Ordinal)) throw new ArgumentException("Unknown argument: " + name);
            name = name[2..];
            if (options.ContainsKey(name)) throw new ArgumentException("Duplicate argument: --" + name);
            if (name == "allow-software") options[name] = "true";
            else if (++index < args.Length && !args[index].StartsWith("--", StringComparison.Ordinal) && args[index].Length > 0) options[name] = args[index];
            else throw new ArgumentException("Missing value for --" + name);
        }
        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) => options.GetValueOrDefault(name) ?? throw new ArgumentException("Provide --" + name + ".");
    private static string Clean(string text) => new(text.Select(character => char.IsControl(character) ? ' ' : character).ToArray());

    private static Secret ReadPassword(string prompt)
    {
        if (Console.IsInputRedirected) throw new InvalidOperationException("Key backup/restore requires an interactive terminal; passwords are never accepted in arguments or environment variables.");
        Console.Write(prompt);
        var secret = new Secret();
        var oldControl = Console.TreatControlCAsInput;
        try
        {
            Console.TreatControlCAsInput = true;
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0) throw new OperationCanceledException();
                if (key.Key == ConsoleKey.Enter) return secret;
                if (key.Key == ConsoleKey.Backspace) secret.Remove();
                else if (!char.IsControl(key.KeyChar)) secret.Add(key.KeyChar);
            }
        }
        catch { secret.Dispose(); throw; }
        finally { Console.TreatControlCAsInput = oldControl; Console.WriteLine(); }
    }

    private sealed class Secret : IDisposable
    {
        private readonly char[] buffer = new char[1024];
        private int length;
        public ReadOnlySpan<char> Value => buffer.AsSpan(0, length);
        public void Add(char value)
        {
            if (length == buffer.Length) throw new ArgumentException("Password exceeds 1024 characters.");
            buffer[length++] = value;
        }
        public void Remove() { if (length > 0) buffer[--length] = '\0'; }
        public void Dispose() { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer.AsSpan())); length = 0; }
    }
}
