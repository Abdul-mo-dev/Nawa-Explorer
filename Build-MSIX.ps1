[CmdletBinding(DefaultParameterSetName = 'Signed')]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Identity,
    [Parameter(Mandatory = $true)][string]$PublisherDisplayName,
    [Parameter(Mandatory = $true, ParameterSetName = 'Signed')][string]$CertificateThumbprint,
    [Parameter(Mandatory = $true, ParameterSetName = 'Unsigned')][switch]$Unsigned,
    [Parameter(Mandatory = $true, ParameterSetName = 'Unsigned')][string]$Publisher,
    [ValidateSet('x64', 'arm64')][string]$Architecture = 'x64',
    [uri]$UpdatesBaseUri,
    [uri]$TimestampUri,
    [switch]$UseExistingPublication,
    [string]$WindowsSdkDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/msix')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) { throw 'MSIX packing/signing uses the Windows SDK on Windows. The C# staging tool can run on other platforms.' }
if ($TimestampUri -and ($TimestampUri.Scheme -ne 'https' -or $TimestampUri.UserInfo)) { throw 'Use an HTTPS RFC 3161 timestamp service without URL credentials.' }

function Invoke-Checked([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable failed with exit code $LASTEXITCODE." }
}
function Find-SdkTool([string]$Name) {
    if ($WindowsSdkDirectory) {
        $candidate = Join-Path $WindowsSdkDirectory $Name
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { throw "Cannot find $candidate." }
        return $candidate
    }
    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    $versions = @(Get-ChildItem -LiteralPath $sdkRoot -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending)
    foreach ($directory in $versions) {
        $candidate = Join-Path $directory.FullName "x64/$Name"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    throw "Install the Windows SDK including $Name, or supply -WindowsSdkDirectory."
}

$makeAppx = Find-SdkTool 'makeappx.exe'
$signTool = $null
if (-not $Unsigned) {
    $normalized = $CertificateThumbprint.Replace(' ', '').ToUpperInvariant()
    if ($normalized -notmatch '^[A-F0-9]{40}$') { throw 'Supply the SHA-1 thumbprint of your existing code-signing certificate in Cert:\CurrentUser\My.' }
    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$normalized"
    if (-not $certificate.HasPrivateKey) { throw 'The selected certificate has no accessible private key.' }
    if ($certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) { throw 'The selected code-signing certificate is not currently valid.' }
    $codeSigning = @($certificate.EnhancedKeyUsageList | Where-Object { $_.ObjectId.Value -eq '1.3.6.1.5.5.7.3.3' })
    if ($codeSigning.Count -eq 0) { throw 'The selected certificate must permit code signing.' }
    $Publisher = $certificate.Subject
    $signTool = Find-SdkTool 'signtool.exe'
}

Push-Location $PSScriptRoot
try {
    $runtime = "win-$Architecture"
    if (-not $UseExistingPublication) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -Publish -Runtime $runtime }
    $publication = Join-Path $PSScriptRoot "publish/$runtime"
    # Reused publications must satisfy the same dependency, architecture,
    # notice and exact native-media checks as freshly published applications.
    Invoke-Checked 'dotnet' @('restore', 'tools/Nawa.Verify/Nawa.Verify.csproj', '--locked-mode', '--disable-parallel', '-m:1')
    Invoke-Checked 'dotnet' @('build', 'tools/Nawa.Verify/Nawa.Verify.csproj', '--no-restore', '-c', 'Release', '--nologo', '-m:1', '/p:UseSharedCompilation=false')
    foreach ($applicationChild in @('', 'cli', 'ocr', 'admin')) {
        $applicationDirectory = if ($applicationChild) { Join-Path $publication $applicationChild } else { $publication }
        Invoke-Checked 'dotnet' @('run', '--project', 'tools/Nawa.Verify', '--no-build', '--no-restore', '-c', 'Release', '--', 'distribution', $applicationDirectory, '--runtime', $runtime)
    }
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $packageName = "Nawa-$Version-$Architecture.msix"
    $package = Join-Path $output $packageName
    $feed = Join-Path $output "Nawa-$Architecture.appinstaller"
    if (Test-Path -LiteralPath $package) { throw 'That package version already exists. Increase the version or choose a new output directory.' }
    $staging = Join-Path $output ('.stage-' + [guid]::NewGuid().ToString('N'))
    try {
        $toolArgs = @('run', '--project', 'tools/Nawa.Distribution', '-c', 'Release', '--', 'stage', '--publish', $publication, '--out', $staging,
            '--icon', (Join-Path $PSScriptRoot 'src/Nawa.Desktop/Assets/Nawa.ico'), '--identity', $Identity, '--publisher', $Publisher,
            '--publisher-name', $PublisherDisplayName, '--version', $Version, '--arch', $Architecture)
        if ($UpdatesBaseUri) { $toolArgs += @('--updates', $UpdatesBaseUri.AbsoluteUri) }
        Invoke-Checked 'dotnet' $toolArgs
        Invoke-Checked $makeAppx @('pack', '/d', $staging, '/p', $package, '/h', 'SHA256')
        if (-not $Unsigned) {
            $signArgs = @('sign', '/fd', 'SHA256', '/sha1', $normalized)
            if ($TimestampUri) { $signArgs += @('/tr', $TimestampUri.AbsoluteUri, '/td', 'SHA256') }
            $signArgs += $package
            Invoke-Checked $signTool $signArgs
            Invoke-Checked $signTool @('verify', '/pa', '/v', $package)
        }
        # Publish the feed only after packing and, when requested, signature verification succeed.
        if ($UpdatesBaseUri) {
            $temporaryFeed = $feed + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
            Copy-Item -LiteralPath (Join-Path $staging "Nawa-$Architecture.appinstaller") -Destination $temporaryFeed
            Move-Item -LiteralPath $temporaryFeed -Destination $feed -Force
        }
        $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
        [ordered]@{ identity = $Identity; publisher = $Publisher; version = $Version; architecture = $Architecture; package = $packageName;
            sha256 = $hash; signed = (-not [bool]$Unsigned); timestampService = $(if ($TimestampUri) { $TimestampUri.AbsoluteUri } else { $null });
            updateFeed = $(if ($UpdatesBaseUri) { "Nawa-$Architecture.appinstaller" } else { $null }) } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output "$packageName.json") -Encoding utf8
        Write-Host "Package: $package"
        if ($Unsigned) { Write-Host 'This package is unsigned. It must be signed by an authorized trusted publisher before normal installation.' }
        elseif ($UpdatesBaseUri) { Write-Host "Upload the signed package and $feed to the configured HTTPS directory, preserving these names." }
    } catch {
        # Never leave a failed or partially signed file looking like a completed release.
        if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package -Force }
        throw
    } finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    }
} finally { Pop-Location }
