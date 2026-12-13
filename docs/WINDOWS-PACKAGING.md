# Windows installation, system OCR and updates

The native application is C#/.NET/Avalonia. The portable publication includes its .NET runtime, native graphics/PDF/media libraries, a separate CLI, the existing administrator approval utility and `ocr/nawa-ocr.exe`. Keep the complete publication together.

## Portable build

From the standalone source directory, run:

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

Use `win-arm64` for an ARM64 publication. The helper checks dependencies, retained notices and every pinned native-media file before replacing a completed publication. Windows Release entry points use the existing Nawa PC approval authority. The public authority is included; the private signing key is not distributed or replaced.

Portable Nawa can edit Office files, use hosted models and run the ordinary document workflows. **Windows system OCR needs installed package identity.** A successful cross-build or copying `nawa-ocr.exe` next to the app does not create that identity.

## Build an installable package

Install the .NET 10 SDK and the Windows SDK containing MakeAppx and SignTool. Select your existing, valid code-signing certificate in `Cert:\CurrentUser\My`; the script obtains the package Publisher from that certificate's subject. Use a stable package identity and increase its four-part version for updates.

```powershell
.\Build-MSIX.ps1 `
  -Version '1.0.0.0' `
  -Identity 'Nawa.Desktop' `
  -PublisherDisplayName 'Nawa' `
  -CertificateThumbprint 'YOUR_EXISTING_CERTIFICATE_THUMBPRINT' `
  -Architecture x64
```

The thumbprint is a placeholder for your certificate. The script publishes the application, stages the manifest/assets, packs the MSIX, signs it and verifies the signature. `-UseExistingPublication` reuses `publish/win-x64` or `publish/win-arm64`. Before staging either a new or reused publication, the script reruns the desktop, CLI, OCR-helper and administrator distribution audits, including the exact native-media payload hashes. `-WindowsSdkDirectory` can select the directory containing the SDK executables. `-TimestampUri` accepts your HTTPS RFC 3161 service.

The manifest includes English, Japanese and Arabic resources, full-trust native activation, the command-line alias and a hidden OCR acceptance entry point. It targets Windows 10 build 19041 or later. Installing a package still requires Windows to trust its publisher. The build script does not generate or trust a certificate, change machine policy, or bypass Nawa PC approval.

For unsigned packaging inspection, use `-Unsigned -Publisher 'CN=Your Publisher'` instead of a certificate thumbprint. Such a package must be signed appropriately before normal installation.

## Install and check the real Windows OCR service

Install the signed MSIX with the Windows installer or `Add-AppxPackage`, complete the existing Nawa PC approval if requested, then run from the source directory:

```powershell
.\Verify-Windows.ps1 -Identity 'Nawa.Desktop'
```

This activates the helper through the installed package and writes a new, uniquely named acceptance report. The helper checks real package identity, actual `Windows.Media.Ocr` availability, installed recognizer languages and recognition of generated text. English is required for the acceptance sample; Japanese and Arabic samples run when their Windows recognizers are installed. The report records unavailable languages explicitly. It does not fabricate confidence values that the API does not supply.

In Nawa, image/PDF OCR selectors list the installed Windows language tags. **Auto** uses Windows language preferences. Install additional language OCR capabilities through Windows language settings, reopen the app and check availability again. Multiple-language strings are not treated as an installed recognizer. Native PDF text remains extractable when OCR is unavailable; mixed-page extraction reports any partial image coverage.

After the helper report passes, check the actual window, Arabic/Japanese text input, document previews, a scanned PDF, audio/video playback, microphone recording and the printers you intend to use. Those device and OS interactions are separate from cross-platform automated tests. `Verify-Windows.ps1` marks UI, printer and live-account checks as untested instead of asserting that they occurred.

## App Installer updates

Pass an HTTPS directory URL to the packaging command:

```powershell
.\Build-MSIX.ps1 `
  -Version '1.0.1.0' `
  -Identity 'Nawa.Desktop' `
  -PublisherDisplayName 'Nawa' `
  -CertificateThumbprint 'YOUR_EXISTING_CERTIFICATE_THUMBPRINT' `
  -Architecture x64 `
  -UpdatesBaseUri 'https://your-download-host.example/nawa/'
```

Upload the signed versioned MSIX, its receipt and the generated `Nawa-x64.appinstaller` to that directory using their generated names. The feed checks on launch at a six-hour interval and does not force a downgrade. Keep identity, publisher and architecture consistent between updates. The script produces the files; it does not upload or publish them automatically.

Redistributions that contain LibVLC must also retain its notices and the accompanying `Nawa-Native-Media-Sources.zip`. The source archive is separate from the normal application download and is not needed for an ordinary .NET/NuGet build.

## Evidence boundaries

Automated tests check manifests, localized resources, exact executable architecture, safe staging, update-feed constraints, source/native-payload hashes and acceptance-report validation. They do not establish that a certificate is trusted on another PC or that a particular Windows installation has the required OCR languages. Use the packaged acceptance report for that evidence.

Primary platform references: [Windows.Media.Ocr](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr), [MakeAppx](https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool), and [App Installer update settings](https://learn.microsoft.com/en-us/windows/msix/app-installer/update-settings).
