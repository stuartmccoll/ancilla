<#
.SYNOPSIS
    Builds the Windows installer: a self-contained publish of the desktop app, packed by Inno Setup,
    with a SHA-256 checksum file. The release workflow runs it; you can too, on Windows.

.DESCRIPTION
    Needs Windows, the .NET 10 SDK, the MAUI workload (dotnet workload install maui) and Inno Setup 6
    (winget install JRSoftware.InnoSetup). Everything lands in artifacts/ (gitignored):

        artifacts/publish/   the app, self-contained, with the Windows App SDK runtime bundled
        artifacts/release/   Ancilla-<version>-win-x64-setup.exe and SHA256SUMS.txt

.EXAMPLE
    ./installer/build.ps1 -Version 1.0.0
#>
param(
    # The version, as in the tag without its "v": 1.2.0, or a pre-release such as 1.2.0-beta.1.
    [string] $Version = '0.0.0-dev',
    # A whole number that goes up with every build (the workflow's run number).
    [int] $BuildNumber = 1
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' isn't major.minor.patch, with an optional -suffix."
}
# Windows' version resources take numbers only.
$numeric = "$($Matches[1]).$($Matches[2]).$($Matches[3])"

# Found before the publish, which takes minutes, so a missing Inno Setup fails straight away.
$iscc = (Get-Command iscc -ErrorAction SilentlyContinue)?.Source
if (-not $iscc) {
    $iscc = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup' }

$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root 'artifacts/publish'
$release = Join-Path $root 'artifacts/release'
foreach ($dir in $publish, $release) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item $dir -ItemType Directory | Out-Null
}

# Self-contained, so no .NET install is needed, and with the Windows App SDK runtime bundled, so a clean
# machine isn't asked to install that either. ContinuousIntegrationBuild maps source paths in the
# binaries to /_/, and DebugType=none leaves the .pdb files out, so no machine paths ship.
Write-Host "Publishing Ancilla $Version (build $BuildNumber)"
dotnet publish (Join-Path $root 'src/Ancilla.App/Ancilla.App.csproj') `
    --configuration Release `
    --framework net10.0-windows10.0.19041.0 `
    --runtime win-x64 `
    --self-contained true `
    --output $publish `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:Version=$Version `
    -p:ApplicationDisplayVersion=$numeric `
    -p:ApplicationVersion=$BuildNumber `
    -p:ContinuousIntegrationBuild=true `
    -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

Write-Host 'Building the installer'
& $iscc /Qp "/DAppVersion=$Version" "/DNumericVersion=$numeric" "/DSourceDir=$publish" "/DOutputDir=$release" `
    (Join-Path $PSScriptRoot 'Ancilla.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)." }

# In sha256sum's format with Unix line endings, so `sha256sum -c SHA256SUMS.txt` checks it; on Windows,
# compare it with Get-FileHash by eye.
$sums = Get-ChildItem $release -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
[IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"))
Write-Host ''
$sums | Write-Host
