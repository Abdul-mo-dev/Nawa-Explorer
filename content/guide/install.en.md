# Install and run the standalone edition

This edition builds from its own directory using C#/.NET and Avalonia. It does not require an earlier Nawa installation, Electron, Node.js, npm, Rust, or the previous editor workers. Native drawing, font, database and PDF libraries are supplied through the .NET build. The normal UI and Office editors are native controls.

## Run from source

Install the .NET 10 SDK. Open a terminal in the standalone project directory containing `global.json` and `src`. Restore/build the complete solution, then launch the desktop:

```powershell
dotnet restore .\Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build .\Nawa.slnx --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\src\Nawa.Desktop\Nawa.Desktop.csproj --no-build
```

Use the SDK version range declared by `global.json`. NuGet restores the managed and native package dependencies. No command in this workflow needs the earlier repository's JavaScript toolchain.

## Published application

A self-contained publication includes the .NET runtime for its target platform. For example, a Windows x64 publication can be produced with:

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

The helper writes the complete portable distribution to `publish\win-x64`: launch `Nawa.exe` for the desktop or `.\cli\nawa.exe help` for the command line. Keep the whole folder together. A self-contained publication needs no separately installed .NET runtime; a framework-dependent build does. This command does not create a signed installer or a Microsoft Store package. A successful cross-build does not verify the application's native dialogs, rendering, or installed behavior on another OS.

## Linux and macOS

Run `bash build.sh --test --smoke` to build and check the solution, then `dotnet run --project src/Nawa.Desktop --no-build`. To publish a self-contained Linux x64 distribution, run `bash build.sh --publish linux-x64`. The helpers also accept `win-arm64`, `linux-arm64`, `osx-x64` and `osx-arm64`.

Linux requires a graphical desktop, fontconfig and FreeType. WSL requires WSLg or another graphical environment to display the window. A source build is independent of the earlier application; extract the complete standalone source into a new directory instead of applying an incremental patch from a different revision.

## Approval and credentials

Packaged Windows Release builds retain signed PC approval. Follow the approval window to create a request and import the authorized approval file. Source Debug builds follow the development policy. This does not authorize editing the approval authority or bypassing the release check.

Windows protects stored credentials with the operating system. On platforms that require the application vault passphrase, unlock or create the vault when prompted. Keep that passphrase available; choosing a new unrelated passphrase does not recover encrypted credentials.

### Administrator approval without the old runtime

Approval administration is also native C#. In a complete Windows publication, use the `admin` executable under the Windows account that owns the existing signing key:

```powershell
.\admin\nawa-approval.exe help
.\admin\nawa-approval.exe issue --request "C:\Approvals\PC-01.nawa-request" --licensee "Owner / PC-01" --out "C:\Approvals\PC-01.nawa-license"
```

`list` shows issued approvals. `backup --out` creates a password-encrypted PEM; `restore --from` restores only an encrypted backup matching the authority already trusted by Nawa. The key store remains `%LOCALAPPDATA%\Nawa-License-Authority` under current-user Windows DPAPI, and no signing key is distributed. Existing keys and output files are preserved. There is no authority-initialization command. Add `--allow-software` only after reviewing a software-key request. Optional `--expires yyyy-MM-dd` ends at 23:59:59.999 UTC on that date. See `docs/APPROVAL-ADMIN.md` in the standalone source for source commands, hidden-password backup/restore, and an explicit alternate administrator directory.

## Data and migration

The default profile uses the platform's local application-data folder under `NawaStandalone`. To run an isolated development profile, set `NAWA_DATA_DIR` to a separate absolute folder before launch. Back up the profile and your documents before moving between editions.

To import a supported earlier profile, close the old app and use **Settings → About Nawa → Preview import**. Read the detected records, then confirm import. Credentials must be configured again and knowledge indexes rebuilt. See [Settings](settings-integrations).

If startup fails, read the displayed error, confirm the target OS and runtime, and report diagnostics from About Nawa after a successful launch. There is no required local web-server URL to open. See [Troubleshooting](troubleshooting).

## Optional feature prerequisites

Interactive HTML preview uses the operating system web component: WebView2 on Windows, WebKitGTK on Linux, and WKWebView on macOS. It is loaded when opening HTML Preview, not to run Nawa's main interface. Native Markdown, diagrams/math, Office editors and the guide do not require it.

DOC/DOT (Word 97–2003), RTF, PPT/PPS/POT, HWP5/HWPX, OpenDocument ODT/ODP/ODS and binary XLS/XLSB imports use native C# adapters. No installed LibreOffice converter is required. Imports preserve the original and require Save as to a supported modern format. Unsupported source features are reported; check the converted layout.

OCR uses the Windows system API on Windows 10 version 2004 or later. It requires the signed MSIX installation with package identity, the existing PC approval, and an OCR language installed in Windows. The portable distribution and non-Windows systems report OCR as unavailable. Tesseract, traineddata downloads and a separate OCR runtime are not required. The language picker lists the languages actually available on this PC. See [PDF and images](pdf). Linux/macOS printing uses configured CUPS printers.

The full publication also includes the C# command-line executable in `cli`. Run it separately with its own profile when the desktop is using the default profile; see [CLI and automation](cli). Keep the entire publication folder, including Content, licenses, native libraries, and the OCR helper.
