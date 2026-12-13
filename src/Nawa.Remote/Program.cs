using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Nawa.Core.Contracts;
using Nawa.Documents;
using Nawa.Licensing;
using Nawa.Remote.Components;

namespace Nawa.Remote;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            EnsureApproval();
            var builder = WebApplication.CreateBuilder(args);
            var options = builder.Configuration.GetSection("NawaServer").Get<ServerOptions>() ?? new ServerOptions(); options.Validate();
            if (args.Length > 0 && args[0] is "--create-admin" or "--create-user" or "--reset-password")
            {
                if (args.Length != 2) throw new ArgumentException("Supply the account name after the account-management command.");
                var users = new RemoteUsers(options); var password = ReadPassword();
                if (args[0] == "--reset-password")
                {
                    var user = (await users.ListAsync()).SingleOrDefault(x => x.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Account not found.");
                    await users.ResetPasswordAsync(user.Id, password); Console.WriteLine("Password changed and existing sessions revoked.");
                }
                else { var user = await users.CreateAsync(args[1], password, args[0] == "--create-admin"); Console.WriteLine("Created account: " + user.Name); }
                return 0;
            }
            Configure(builder, options);
            await using var app = builder.Build(); ConfigurePipeline(app, options); await app.RunAsync(); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    public static void Configure(WebApplicationBuilder builder, ServerOptions options)
    {
        options.Validate(); builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<RemoteUsers>(); builder.Services.AddSingleton<HostedProfiles>(); builder.Services.AddSingleton<SharedModels>();
        builder.Services.AddHostedService<ProfileMaintenance>(); builder.Services.AddScoped<RemoteSession>();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents(o => o.DetailedErrors = false);
        builder.Services.AddCascadingAuthenticationState();
        var protection = builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataDirectory, "keys"))).SetApplicationName("Nawa.Remote.v1");
        if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
        {
            cookie.Cookie.Name = "Nawa.Remote.Session"; cookie.Cookie.HttpOnly = true; cookie.Cookie.SameSite = SameSiteMode.Strict;
            cookie.Cookie.SecurePolicy = new Uri(options.PublicOrigin).Scheme == "https" ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            cookie.LoginPath = "/login"; cookie.AccessDeniedPath = "/login"; cookie.ExpireTimeSpan = TimeSpan.FromHours(8); cookie.SlidingExpiration = false;
            cookie.Events.OnValidatePrincipal = async context =>
            {
                if (context.Principal is null || await context.HttpContext.RequestServices.GetRequiredService<RemoteUsers>().ValidateAsync(context.Principal, context.HttpContext.RequestAborted) is null)
                { context.RejectPrincipal(); await context.HttpContext.SignOutAsync(); }
            };
        });
        builder.Services.AddAuthorization(); builder.Services.AddAntiforgery();
        builder.Services.Configure<FormOptions>(form => { form.MultipartBodyLengthLimit = options.UploadLimitBytes; form.ValueLengthLimit = 16_384; form.ValueCountLimit = 20; });
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = options.UploadLimitBytes + 65536);
        builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            forwarded.ForwardLimit = 1; forwarded.KnownProxies.Clear(); forwarded.KnownProxies.Add(IPAddress.Loopback); forwarded.KnownProxies.Add(IPAddress.IPv6Loopback);
        });
        builder.Services.AddRateLimiter(rate => rate.AddPolicy("login", context => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
    }

    public static void ConfigurePipeline(WebApplication app, ServerOptions options)
    {
        var origin = new Uri(options.PublicOrigin);
        app.UseForwardedHeaders();
        app.Use(async (context, next) =>
        {
            if (!context.Request.Host.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) || context.Request.Host.Port.GetValueOrDefault(context.Request.IsHttps ? 443 : 80) != origin.Port || origin.Scheme == "https" && !context.Request.IsHttps)
            { context.Response.StatusCode = StatusCodes.Status400BadRequest; await context.Response.WriteAsync("Use the configured Nawa server origin."); return; }
            if (context.Request.Headers.Origin is { Count: > 0 } supplied && !string.Equals(supplied.ToString().TrimEnd('/'), origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'; object-src 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff"; context.Response.Headers["Referrer-Policy"] = "same-origin";
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
        app.UseExceptionHandler(error => error.Run(async context => { context.Response.StatusCode = 500; await context.Response.WriteAsync("The operation could not complete. Your existing data was retained."); }));
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapGet("/login", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            var token = antiforgery.GetAndStoreTokens(context);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(LoginPage(token.FormFieldName, token.RequestToken!, context.Request.Query.ContainsKey("failed")));
        });
        app.MapPost("/login", async (HttpContext context, RemoteUsers users, IAntiforgery antiforgery) =>
        {
            if (!await ValidateForm(context, antiforgery)) return;
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var login = await users.LoginAsync(form["name"].ToString(), form["password"].ToString(), context.RequestAborted);
            if (login is null) { context.Response.Redirect("/login?failed=1"); return; }
            await context.SignInAsync(RemoteUsers.Principal(login), new AuthenticationProperties { IsPersistent = false, ExpiresUtc = login.Expires }); context.Response.Redirect("/");
        }).RequireRateLimiting("login");
        app.MapPost("/logout", async (HttpContext context, RemoteUsers users, IAntiforgery antiforgery) =>
        {
            if (!await ValidateForm(context, antiforgery)) return;
            await users.RevokeAsync(context.User, context.RequestAborted); await context.SignOutAsync(); context.Response.Redirect("/login");
        }).RequireAuthorization();
        app.MapPost("/upload", async (HttpContext context, RemoteUsers users, HostedProfiles profiles, IAntiforgery antiforgery) =>
        {
            if (!await ValidateForm(context, antiforgery)) return;
            var user = await users.ValidateAsync(context.User, context.RequestAborted) ?? throw new UnauthorizedAccessException();
            using var lease = await profiles.AcquireAsync(user, context.RequestAborted); var profile = lease.Profile; var form = await context.Request.ReadFormAsync(context.RequestAborted);
            if (form.Files.Count is < 1 or > 10 || form.Files.Sum(x => x.Length) > options.UploadLimitBytes) { context.Response.StatusCode = 400; await context.Response.WriteAsync("Select up to ten files within the configured upload limit."); return; }
            foreach (var file in form.Files)
            {
                var name = file.FileName;
                if (name.Length is < 1 or > 240 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\')) throw new ArgumentException("Invalid uploaded file name.");
                var destination = profile.Policy.Resolve(name); var temporary = profile.Policy.Resolve(".upload-" + Guid.NewGuid().ToString("N"));
                try
                {
                    await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) await file.CopyToAsync(stream, context.RequestAborted);
                    _ = profile.Policy.Resolve(destination); File.Move(temporary, destination, overwrite: false);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            context.Response.Redirect("/?view=files");
        }).RequireAuthorization();
        app.MapGet("/download", async (HttpContext context, RemoteUsers users, HostedProfiles profiles) =>
        {
            var user = await users.ValidateAsync(context.User, context.RequestAborted) ?? throw new UnauthorizedAccessException();
            using var lease = await profiles.AcquireAsync(user, context.RequestAborted); var profile = lease.Profile; var path = profile.Policy.Resolve(context.Request.Query["path"].ToString(), true);
            return Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: false);
        }).RequireAuthorization();
        app.MapGet("/preview", async (HttpContext context, RemoteUsers users, HostedProfiles profiles) =>
        {
            var user = await users.ValidateAsync(context.User, context.RequestAborted) ?? throw new UnauthorizedAccessException();
            using var lease = await profiles.AcquireAsync(user, context.RequestAborted); var profile = lease.Profile;
            var id = context.Request.Query["documentId"].ToString();
            if (!int.TryParse(context.Request.Query["page"], out var page) || page is < 1 or > 1000 || !long.TryParse(context.Request.Query["revision"], out var revision)) return Results.BadRequest();
            var input = new System.Text.Json.Nodes.JsonObject { ["id"] = id };
            var descriptor = await profile.Application.InvokeAsync("documents.read", input, context.RequestAborted) as System.Text.Json.Nodes.JsonObject;
            if (descriptor is null || descriptor["revision"]?.GetValue<long>() != revision) return Results.Conflict();
            var snapshot = await profile.Application.InvokeAsync("documents.bytes", input, context.RequestAborted);
            var current = await profile.Application.InvokeAsync("documents.read", input, context.RequestAborted);
            if (current?["revision"]?.GetValue<long>() != revision) return Results.Conflict();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted); timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var pdf = await NativeDocumentRenderer.RenderPdfAsync(descriptor.Text("kind")!, Convert.FromBase64String(snapshot!["base64"]!.GetValue<string>()), cancellationToken: timeout.Token);
            var image = await PdfRendering.RenderPageAsync(pdf, page, 1600, timeout.Token);
            return Results.Bytes(image, "image/png");
        }).RequireAuthorization();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode().RequireAuthorization();
    }
    private static async Task<bool> ValidateForm(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException) { context.Response.StatusCode = 400; await context.Response.WriteAsync("This form has expired. Reload the page and try again."); return false; }
    }
    private static string LoginPage(string field, string token, bool failed)
    {
        string E(string value) => HtmlEncoder.Default.Encode(value);
        return "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Nawa · Sign in</title><link rel=\"stylesheet\" href=\"/nawa.css\"></head><body><main class=\"login\"><span class=\"brand\">N</span><h1>Nawa</h1><p>Sign in to your private workspace · ログイン · تسجيل الدخول</p>" +
            (failed ? "<p role=\"alert\">Sign-in failed or the account is temporarily locked.</p>" : "") +
            "<form method=\"post\" action=\"/login\"><input type=\"hidden\" name=\"" + E(field) + "\" value=\"" + E(token) + "\"><label>Account<input name=\"name\" autocomplete=\"username\" maxlength=\"80\" required></label><label>Password<input type=\"password\" name=\"password\" autocomplete=\"current-password\" maxlength=\"1024\" required></label><button type=\"submit\">Sign in</button></form></main></body></html>";
    }
    private static string ReadPassword()
    {
        Console.Write("Password (at least 12 characters): ");
        if (Console.IsInputRedirected) return Console.ReadLine() ?? throw new ArgumentException("Read a password from standard input.");
        var text = new StringBuilder();
        while (true) { var key = Console.ReadKey(true); if (key.Key == ConsoleKey.Enter) break; if (key.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; } else if (!char.IsControl(key.KeyChar) && text.Length < 1024) text.Append(key.KeyChar); }
        Console.WriteLine(); return text.ToString();
    }
    private static void EnsureApproval()
    {
#if !DEBUG
        if (!OperatingSystem.IsWindows()) return;
        var authority = ApprovalAuthority.LoadEmbedded();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nawa", "Licensing", authority.AuthorityId);
        var approval = new OfflineApprovalService(authority, new WindowsDeviceIdentity(), directory).Status();
        if (!approval.Approved) throw new UnauthorizedAccessException("This Windows server account needs the existing signed Nawa PC approval before starting the remote service. " + approval.Message);
#endif
    }
}
