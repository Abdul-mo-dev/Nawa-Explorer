# Windows SDK .NET projection runtime notices

This directory retains publisher evidence for **Microsoft.Windows.SDK.NET.Ref 10.0.19041.57** used by Nawa's Windows system OCR helper. It is a Windows SDK targeting pack that also supplies runtime projection assemblies. Its NuGet metadata declares `https://aka.ms/WinSDKLicenseURL` rather than bundling the ordinary .NET runtime `LICENSE.TXT` and third-party notice files.

## Publisher terms and redistribution list

`Windows-SDK-LICENSE.md` and `Windows-SDK-REDIST.md` are the verbatim Markdown responses from Microsoft's official license and redistribution pages, collected on 2026-12-12. The license text identifies `EULAID:WIN10SDK.RTM.AUG_2018_en-US`. The official REDIST section named **Microsoft.Windows.SDK.NET.Ref** expressly lists the net8.0 SDK projection and `WinRT.Runtime.dll` and describes redistribution of the unmodified package files as part of an application that calls WinRT APIs. The full publisher terms and requirements apply; these files are not relabeled as MIT.

Official sources:

- https://learn.microsoft.com/en-us/legal/windows-sdk/license
- https://learn.microsoft.com/en-us/legal/windows-sdk/redist
- https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57

The Markdown files retain the publisher's relative links. Resolve those links against their respective Microsoft Learn source page. `PACKAGE.nuspec` and `RuntimeList.xml` are unmodified copies from the exact restored package. The manifest pins the original package archive, its metadata, and all three runtime projection assemblies by length and SHA-256.

## C#/WinRT attribution

The packaged `WinRT.Runtime.dll` identifies **C#/WinRT v2.2.0.241111.1**, file version **2.2.0.48161**, and source commit **8649ee3eeb2445ca2a36d80d878ef60b96a6c65d** in its embedded assembly metadata. `CsWinRT-LICENSE.txt` and `CsWinRT-NOTICE.txt` are retained verbatim from the `nuget` directory of that exact Microsoft repository commit.

The MIT license covers C#/WinRT. The complete upstream NOTICE catalog is retained without alteration; its Mono.Cecil and System.CommandLine entries describe the upstream tool distribution and do not assert that those developer tools are deployed by the OCR helper. The published application dependency inventory determines its actual shipped assemblies. The SDK's publisher terms remain separately retained above.

## Verification behavior

`Nawa.Verify notices` uses this evidence only for runtime pack `Microsoft.Windows.SDK.NET.Ref/10.0.19041.57`, only after the manifest matches the verifier's reviewed SHA-256 pin, and only after the restored package archive/metadata/runtime bytes and every retained notice match their recorded hashes. A different package version, missing file, modified cache, or edited notice fails the gate. Ordinary .NET runtime packs continue to require their actual bundled license and third-party notice files. The generated binary distribution keeps this evidence under `licenses/dotnet/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57`.
