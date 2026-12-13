namespace Nawa.Remote;

public sealed record ServerOptions
{
    public string DataDirectory { get; init; } = Path.GetFullPath(Environment.GetEnvironmentVariable("NAWA_SERVER_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NawaServer"));
    public string PublicOrigin { get; init; } = "http://localhost:7443";
    public long UploadLimitBytes { get; init; } = 64 * 1024 * 1024;
    public int MaximumActiveUsers { get; init; } = 32;

    public void Validate()
    {
        if (!Path.IsPathFullyQualified(DataDirectory)) throw new ArgumentException("The remote service data directory must be absolute.");
        if (!Uri.TryCreate(PublicOrigin, UriKind.Absolute, out var origin) || origin.UserInfo.Length > 0 || origin.Query.Length > 0 || origin.Fragment.Length > 0 || origin.AbsolutePath != "/" ||
            origin.Scheme != "https" && !(origin.Scheme == "http" && origin.IsLoopback))
            throw new ArgumentException("PublicOrigin must be an HTTPS origin, or HTTP localhost for local development.");
        if (UploadLimitBytes is < 1024 or > 1024L * 1024 * 1024 || MaximumActiveUsers is < 1 or > 1000) throw new ArgumentException("Invalid server resource limits.");
        Directory.CreateDirectory(DataDirectory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
