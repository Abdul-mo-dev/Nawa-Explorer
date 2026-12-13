# Optional Nawa C# remote service

`Nawa.Remote.slnx` is a separate ASP.NET Core/Blazor Server application for authenticated remote access. The native Avalonia desktop and its CLI do not reference this project, do not start it and do not ship its ASP.NET runtime. Build it only when a multiuser service is required.

The service reuses the C# agent, document, analytics and knowledge services. It provides accounts, administrator-managed model endpoints, per-user conversations and files, uploads/downloads, native Office-to-PDF/page-image previews, reviewed document actions and English/Japanese/Arabic workspace copy. Its browser interface is a separate client; it does not embed or replace the Avalonia Office editors.

## Run locally

Run these commands from the standalone source directory:

```powershell
dotnet restore .\Nawa.Remote.slnx --locked-mode --disable-parallel -m:1
dotnet build .\Nawa.Remote.slnx --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\src\Nawa.Remote --no-build -- --create-admin abdul
dotnet run --project .\src\Nawa.Remote --no-build
```

The account command prompts for a password without echoing it. Accounts use 3–80 character names and passwords of at least 12 characters. Open `http://localhost:7443`, sign in, and configure a shared HTTP model endpoint in the administrator interface. Model protocol, endpoint and identifier must match your provider. The server does not launch a local model executable; start that service separately if required.

`--create-user account-name` creates an ordinary account. `--reset-password account-name` changes its password and revokes existing sessions. Administrators can also enable/disable accounts in the UI. Disabling an active account suspends its profile, cancels current agent/indexing work and checkpoints open documents without disposing a profile still in use by another request.

## Configuration and deployment

Configuration is in the `NawaServer` section of `appsettings.json` or standard .NET environment variables:

| Setting | Default / behavior |
| --- | --- |
| `NawaServer__PublicOrigin` | `http://localhost:7443`; remote deployments require an HTTPS origin with no path/query |
| `NawaServer__DataDirectory` | Absolute private data directory; `NAWA_SERVER_DATA_DIR` supplies the default when no explicit configuration overrides it |
| `NawaServer__UploadLimitBytes` | 67,108,864 bytes across a request; a document's own format limits still apply |
| `NawaServer__MaximumActiveUsers` | 32 loaded profiles; idle, unused profiles are checkpointed and evicted after 30 minutes |
| `ASPNETCORE_URLS` | Listening address; the included development setting is `http://localhost:7443` |

For a production build, publish the project separately to a new server directory:

```powershell
dotnet publish .\src\Nawa.Remote -c Release -r win-x64 --self-contained true `
  -o .\publish\remote-win-x64 -m:1 /p:UseSharedCompilation=false
```

Choose your deployment RID as appropriate. A Windows Release server account must possess the same existing Nawa PC approval used by the native application. The server does not create a new trusted authority. Keep this publication separate from `publish/win-x64`.

Use TLS at Kestrel or a reverse proxy on the same host. The service accepts forwarded scheme/client headers only from loopback proxies, checks Host and Origin against the configured public origin, and rejects unexpected origins. If using a proxy on another machine, explicitly review and configure that trust boundary in `Program.Configure`; do not expose a development HTTP origin as a remote endpoint.

Back up the entire private data directory, including `users.sqlite3`, user profiles and Data Protection keys. Windows protects persisted key material with DPAPI; other platforms use the restricted server directory. Losing those keys prevents decryption of saved secrets. Run the service under a dedicated OS account with access only to its intended data and network services.

## Isolation and request behavior

Each user has a distinct physical file root, database, recovery store and credential protection purpose. Path checks resolve symlinks and reject traversal/cross-user paths. Agent operations pass through the same access policy as direct requests. The hosted policy excludes host shell execution, arbitrary local executable/model launch and stdio MCP processes.

Cookie sessions expire after eight hours; logout, password reset and account disable revoke their persisted session state. Mutating forms require antiforgery validation. Uploads do not overwrite existing files, downloads require a valid current session, and document previews are bound to the requested document revision. Reference-counted profile leases keep active HTTP and UI work alive during idle cleanup.

## Verification scope

`tests/Nawa.Remote.Tests` exercises password/account state, session revocation, actual HTTP login/antiforgery/Host/Origin behavior, guarded downloads, cross-user path and credential isolation, active profile leases and account suspension. Run it separately:

```powershell
dotnet test .\tests\Nawa.Remote.Tests --no-restore -m:1
```

These tests do not authenticate a live model/provider account, operate your reverse proxy, or prove browser/device behavior on every client. The native application's Office rendering and document-operation tests apply to the shared engines; desktop interaction tests apply to Avalonia, not this separate browser client.
