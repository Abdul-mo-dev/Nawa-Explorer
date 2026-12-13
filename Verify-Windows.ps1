[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Identity,
    [string]$ReportDirectory = (Join-Path $PSScriptRoot 'TestResults/windows-acceptance')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) { throw 'Run this acceptance check on the intended Windows PC.' }
$packages = @(Get-AppxPackage -Name $Identity)
if ($packages.Count -ne 1) { throw 'Install exactly one matching Nawa package for this Windows account before verification.' }
$package = $packages[0]
$directory = [IO.Path]::GetFullPath($ReportDirectory)
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$report = Join-Path $directory ('ocr-' + [guid]::NewGuid().ToString('N') + '.json')
Push-Location $PSScriptRoot
try {
    & dotnet run --project tools/Nawa.Distribution -c Release -- activate-ocr --family $package.PackageFamilyName --report $report
    if ($LASTEXITCODE -ne 0) { throw 'Packaged OCR acceptance did not complete. Verify existing PC approval and inspect the helper report.' }
    [ordered]@{ identity = $package.Name; family = $package.PackageFamilyName; version = $package.Version.ToString();
        installLocation = $package.InstallLocation; status = $package.Status.ToString(); ocrReport = $report;
        windows = [System.Environment]::OSVersion.VersionString; userInterfaceTested = $false; liveConnectionsTested = $false; printerTested = $false } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'installation.json') -Encoding utf8
    Write-Host "Windows installation and real OCR reports: $directory"
} finally { Pop-Location }
