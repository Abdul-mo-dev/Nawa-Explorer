[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$Test,
    [switch]$Smoke,
    [switch]$Publish,
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')][string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET 10 SDK, then reopen PowerShell.' }
    if ($Publish -and $Configuration -ne 'Release') { throw 'Publish uses the production approval policy. Pass -Configuration Release.' }
    function Invoke-DotNet {
        & dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE." }
    }
    Invoke-DotNet restore Nawa.slnx --locked-mode --disable-parallel -m:1
    Invoke-DotNet build Nawa.slnx --no-restore -c $Configuration --nologo -m:1 /p:UseSharedCompilation=false
    Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- audit .
    if ($Test) { Invoke-DotNet test Nawa.slnx --no-build -c $Configuration --nologo -m:1 --logger 'trx;LogFilePrefix=nawa' }
    if ($Smoke) { Invoke-DotNet run --project tests/Nawa.Desktop.Smoke --no-build -c $Configuration -- (Join-Path $PSScriptRoot 'TestResults/native') }
    if ($Publish) {
        $output = Join-Path $PSScriptRoot "publish/$Runtime"
        $staging = Join-Path $PSScriptRoot ("publish/.staging-$Runtime-" + [Guid]::NewGuid().ToString('N'))
        $previous = "$staging.previous"
        function Restore-PublishProject([string]$Project) {
            $runtimeLock = Join-Path (Split-Path $Project -Parent) "packages.$Runtime.lock.json"
            if (Test-Path $runtimeLock) { Invoke-DotNet restore $Project -r $Runtime --locked-mode --disable-parallel -m:1 /p:SelfContained=true }
            else {
                Write-Host "Creating the first $Runtime lock graph for $Project; retain the generated lock files with the source."
                Invoke-DotNet restore $Project -r $Runtime --disable-parallel -m:1 /p:SelfContained=true
            }
        }
        try {
            Restore-PublishProject 'src/Nawa.Desktop/Nawa.Desktop.csproj'
            Invoke-DotNet publish src/Nawa.Desktop/Nawa.Desktop.csproj --no-restore -c Release -r $Runtime --self-contained true -o $staging --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
            # The CLI lives in a subdirectory: Nawa.exe and nawa.exe are the same name on Windows.
            Restore-PublishProject 'src/Nawa.Cli/Nawa.Cli.csproj'
            Invoke-DotNet publish src/Nawa.Cli/Nawa.Cli.csproj --no-restore -c Release -r $Runtime --self-contained true -o (Join-Path $staging 'cli') --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
            if ($Runtime.StartsWith('win-', [StringComparison]::Ordinal)) {
                Restore-PublishProject 'src/Nawa.Ocr.Windows/Nawa.Ocr.Windows.csproj'
                Invoke-DotNet publish src/Nawa.Ocr.Windows/Nawa.Ocr.Windows.csproj --no-restore -c Release -r $Runtime --self-contained true -o (Join-Path $staging 'ocr') --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
                Copy-Item LICENSE, NOTICE -Destination (Join-Path $staging 'ocr')
                Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- notices . (Join-Path $staging 'ocr/THIRD-PARTY-NOTICES.md') --assets (Join-Path $PSScriptRoot 'src/Nawa.Ocr.Windows/obj/project.assets.json') --strict
                Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- distribution (Join-Path $staging 'ocr') --runtime $Runtime
                Restore-PublishProject 'tools/Nawa.ApprovalAdmin/Nawa.ApprovalAdmin.csproj'
                Invoke-DotNet publish tools/Nawa.ApprovalAdmin/Nawa.ApprovalAdmin.csproj --no-restore -c Release -r $Runtime --self-contained true -o (Join-Path $staging 'admin') --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
                Copy-Item LICENSE, NOTICE -Destination (Join-Path $staging 'admin')
                Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- notices . (Join-Path $staging 'admin/THIRD-PARTY-NOTICES.md') --assets (Join-Path $PSScriptRoot 'tools/Nawa.ApprovalAdmin/obj/project.assets.json') --strict
                Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- distribution (Join-Path $staging 'admin') --runtime $Runtime
            }
            Copy-Item LICENSE, NOTICE -Destination $staging
            Copy-Item LICENSE, NOTICE -Destination (Join-Path $staging 'cli')
            Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- notices . (Join-Path $staging 'THIRD-PARTY-NOTICES.md') --strict
            Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- notices . (Join-Path $staging 'cli/THIRD-PARTY-NOTICES.md') --assets (Join-Path $PSScriptRoot 'src/Nawa.Cli/obj/project.assets.json') --strict
            Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- distribution $staging --runtime $Runtime
            Invoke-DotNet run --project tools/Nawa.Verify --no-build -c $Configuration -- distribution (Join-Path $staging 'cli') --runtime $Runtime
            if (Test-Path $output) { Move-Item -LiteralPath $output -Destination $previous }
            try { Move-Item -LiteralPath $staging -Destination $output }
            catch { if (Test-Path $previous) { Move-Item -LiteralPath $previous -Destination $output }; throw }
            if (Test-Path $previous) { Remove-Item -LiteralPath $previous -Recurse -Force }
        } finally {
            if (Test-Path $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
        }
        Write-Host "Self-contained application: $output"
    }
} finally { Pop-Location }
