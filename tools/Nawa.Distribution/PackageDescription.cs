using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Distribution;

public sealed record PackageDescription(string Identity, string Publisher, string PublisherDisplayName, string Version, string Architecture, Uri? UpdateBaseUri = null)
{
    public string PackageFileName => $"Nawa-{Version}-{Architecture}.msix";
    public string FeedFileName => $"Nawa-{Architecture}.appinstaller";

    public void Validate()
    {
        if (!Regex.IsMatch(Identity, @"^[A-Za-z0-9][A-Za-z0-9.-]{2,49}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new ArgumentException("Use a stable 3–50 character MSIX identity containing letters, digits, dots or hyphens.");
        if (string.IsNullOrWhiteSpace(Publisher) || Publisher.Length > 2048) throw new ArgumentException("The certificate's exact publisher subject is required.");
        _ = new X500DistinguishedName(Publisher);
        if (string.IsNullOrWhiteSpace(PublisherDisplayName) || PublisherDisplayName.Length > 256) throw new ArgumentException("A publisher display name is required.");
        if (!System.Version.TryParse(Version, out var version) || version.Revision < 0 || new[] { version.Major, version.Minor, version.Build, version.Revision }.Any(x => x is < 0 or > 65535))
            throw new ArgumentException("MSIX version must have four integer components between 0 and 65535.");
        if (Architecture is not ("x64" or "arm64")) throw new ArgumentException("The package architecture must be x64 or arm64.");
        if (UpdateBaseUri is { } url && (!url.IsAbsoluteUri || url.Scheme != "https" || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || !url.AbsolutePath.EndsWith('/')))
            throw new ArgumentException("Use an absolute HTTPS update directory ending with /, without credentials, query or fragment.");
    }

    public XDocument CreateManifest()
    {
        Validate();
        XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace uap5 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/5";
        XNamespace uap10 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
        XNamespace rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        XElement App(string id, string executable, string description, bool hidden = false) =>
            new(ns + "Application", new XAttribute("Id", id), new XAttribute("Executable", executable),
                new XAttribute(uap10 + "RuntimeBehavior", "packagedClassicApp"), new XAttribute(uap10 + "TrustLevel", "mediumIL"),
                new XElement(uap + "VisualElements", new XAttribute("DisplayName", "Nawa"), new XAttribute("Description", description),
                    new XAttribute("Square150x150Logo", @"Assets\Square150x150Logo.png"), new XAttribute("Square44x44Logo", @"Assets\Square44x44Logo.png"),
                    new XAttribute("BackgroundColor", "transparent"), hidden ? new XAttribute("AppListEntry", "none") : null));
        var desktop = App("Nawa", "Nawa.exe", "Nawa native C# workspace and assistant");
        var cli = App("NawaCli", @"cli\nawa.exe", "Nawa command line", true);
        cli.Add(new XElement(ns + "Extensions", new XElement(uap5 + "Extension", new XAttribute("Category", "windows.appExecutionAlias"),
            new XElement(uap5 + "AppExecutionAlias", new XElement(uap5 + "ExecutionAlias", new XAttribute("Alias", "nawa.exe"))))));
        var ocr = App("NawaOcr", @"ocr\nawa-ocr.exe", "Nawa Windows OCR acceptance", true);
        return new(new XDeclaration("1.0", "utf-8", null), new XElement(ns + "Package",
            new XAttribute(XNamespace.Xmlns + "uap", uap), new XAttribute(XNamespace.Xmlns + "uap5", uap5),
            new XAttribute(XNamespace.Xmlns + "uap10", uap10), new XAttribute(XNamespace.Xmlns + "rescap", rescap),
            new XAttribute("IgnorableNamespaces", "uap uap5 uap10 rescap"),
            new XElement(ns + "Identity", new XAttribute("Name", Identity), new XAttribute("Publisher", Publisher), new XAttribute("Version", Version), new XAttribute("ProcessorArchitecture", Architecture)),
            new XElement(ns + "Properties", new XElement(ns + "DisplayName", "Nawa"), new XElement(ns + "PublisherDisplayName", PublisherDisplayName),
                new XElement(ns + "Description", "Native C# agent, documents and connected services"), new XElement(ns + "Logo", @"Assets\StoreLogo.png")),
            new XElement(ns + "Resources", new[] { "en-US", "ja-JP", "ar-SA" }.Select(x => new XElement(ns + "Resource", new XAttribute("Language", x)))),
            new XElement(ns + "Dependencies", new XElement(ns + "TargetDeviceFamily", new XAttribute("Name", "Windows.Desktop"), new XAttribute("MinVersion", "10.0.19041.0"), new XAttribute("MaxVersionTested", "10.0.26100.0"))),
            new XElement(ns + "Applications", desktop, cli, ocr),
            new XElement(ns + "Capabilities", new XElement(rescap + "Capability", new XAttribute("Name", "runFullTrust")))));
    }

    public XDocument CreateUpdateFeed()
    {
        Validate();
        if (UpdateBaseUri is null) throw new InvalidOperationException("Supply an HTTPS update directory to generate an update feed.");
        XNamespace ns = "http://schemas.microsoft.com/appx/appinstaller/2018";
        return new(new XDeclaration("1.0", "utf-8", null), new XElement(ns + "AppInstaller",
            new XAttribute("Version", Version), new XAttribute("Uri", new Uri(UpdateBaseUri, FeedFileName)),
            new XElement(ns + "MainPackage", new XAttribute("Name", Identity), new XAttribute("Publisher", Publisher),
                new XAttribute("Version", Version), new XAttribute("ProcessorArchitecture", Architecture), new XAttribute("Uri", new Uri(UpdateBaseUri, PackageFileName))),
            new XElement(ns + "UpdateSettings", new XElement(ns + "OnLaunch", new XAttribute("HoursBetweenUpdateChecks", 6),
                new XAttribute("ShowPrompt", true), new XAttribute("UpdateBlocksActivation", false)), new XElement(ns + "AutomaticBackgroundTask"))));
    }
}
