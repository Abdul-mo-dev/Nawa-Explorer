# Nawa.Verify

This independent .NET console tool checks the native source tree and produces distribution notices. It has no package dependencies and does not run the application or any external tool.

Run from the standalone root:

```sh
dotnet run --project tools/Nawa.Verify -- audit .
dotnet run --project tools/Nawa.Verify -- notices . output/THIRD-PARTY-NOTICES.md
dotnet run --project tools/Nawa.Verify -- distribution publish/win-x64 --runtime win-x64
dotnet run --project tools/Nawa.Verify -- distribution publish/win-x64/cli --runtime win-x64
dotnet run --project tools/Nawa.Verify -- distribution publish/win-x64/admin --runtime win-x64
```

`audit` resolves project references, source/resource inputs and solution paths inside the supplied tree; detects missing references, source symlinks, legacy build manifests, browser-host packages, and explicit legacy-runtime commands in build/start code. It rejects an unreviewed process-launching source file. The reviewed adapters are configured MCP servers, configured local model executables, approved shell commands, the explicit MXC command/stdio-MCP containment adapter, the bundled Windows system OCR helper, requested OS printing, and user-requested OS file/folder/link handling. The official Copilot SDK owns its pinned agent runtime bundle. Office imports use C# parsers with no external converter process. Exact Desktop package/source allowances permit on-demand document HTML previews and the bounded static chat HTML preview; they do not permit a browser shell or privileged document-script bridge. Generated output/cache directories are excluded. This is a conservative static architecture check, not an execution trace, sandbox, vulnerability scan, or proof of complete feature parity.

`notices` reads `src/Nawa.Desktop/obj/project.assets.json` after restore. It includes all resolved NuGet packages, distinguishing packages with runtime/native assets from build/metadata-only entries. It reads each package's installed `.nuspec`, reports its declared license and project/repository URL, and retains bundled license/notice text verbatim. Unknown license metadata causes exit code 2; `--strict` also fails for review warnings, such as legacy URL-only metadata. No network requests are made.

The source `licenses/manifest.json` supplies exact publisher texts, PDFium/font/grammar notices and source-availability materials omitted from package metadata. An expression-only package with no retained license text needs an entry; unknown metadata does not become a known license merely because a file is present. `content/licenses/manifest.json` covers copied MarkView source, native PDF/OCR components and embedded Noto fonts. Package versions and every retained file/source-asset hash must match. Unlisted bundled document fonts fail verification. Shared notices apply to the actual packages present in each application's graph, so a CLI or administrator subset does not incorrectly require unrelated UI packages.

The command copies retained material into sibling `licenses/upstream` and `licenses/content` directories. When its output directory contains a self-contained application, it also reads the published dependency graph and retains the matching runtime pack's license and third-party text in `licenses/dotnet`. Missing runtime attribution fails notice generation.

`distribution` inspects a completed self-contained Desktop, CLI or administrator directory without executing it. It checks the runtime identifier, dependency manifest, .NET runtime, native architecture headers and retained notices. Desktop/CLI also require their render/PDF/database dependencies, the Copilot SDK and matching runtime bundle, and MXC SDK/native assets for supported targets. Windows OCR is an independently audited C# helper using installed Windows recognizers, not bundled OCR models. The Desktop media audit verifies every LibVLC payload file against its pinned size and SHA-256 receipt and rejects missing, extra or changed files. The Windows-only administrator tool instead requires the shared licensing assembly, ProtectedData and System.Management, and must not pull in the desktop, agent or document engines. It rejects copied legacy executables/manifests. The Desktop check excludes its independently audited `cli`, `admin` and `ocr` children. OS graphics/font dependencies, Windows package identity and installed OCR languages, printers and real accounts require target-platform testing; the binary-header checks do not prove those services are installed. Build scripts run this check on every fresh staging output before replacing a previous publish.

Optional arguments:

- `--json report.json` writes structured results for either command.
- `--assets path` selects another restored project assets file, including CLI or administrator, for `notices`.
- `--licenses-directory path` selects the directory for copied notice text.
- `--strict` makes all notice review warnings fail the command.
- `--runtime rid` selects the expected `win`, `linux` or `osx` x64/arm64 runtime for `distribution`.

Exit codes are 0 for success, 1 for a failed source audit, and 2 for missing notice metadata or invalid inputs. A successful notice inventory records publisher declarations; it does not establish that an arbitrary modified distribution satisfies every license.

The fixture tests exercise path escapes, missing references, prohibited startup/build commands, optional process adapters, native dependency inclusion, unknown licenses, copied text, supplemental hashes and version checks, and runtime-pack notices:

```sh
dotnet test tools/Nawa.Verify/Tests/Nawa.Verify.Tests.csproj
```
