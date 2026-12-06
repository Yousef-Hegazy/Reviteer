[CmdletBinding()]
param(
    [string]$CadFile = 'D:\Downloads\Documents\Reviteer\Drawing-.dwg',
    [string]$PreservedRvt = 'D:\Downloads\Documents\Reviteer\Drawing-.rvt',
    [string]$OutputRvt = '',
    [string]$ReleaseRoot = 'artifacts\release',
    [switch]$SkipPackage,
    [switch]$RevitClosed
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot
if ([string]::IsNullOrWhiteSpace($OutputRvt)) {
    $OutputRvt = Join-Path 'artifacts\smoke-output' ("Drawing-_smoke_$(Get-Date -Format 'yyyyMMdd_HHmmss').rvt")
}

if (-not (Test-Path -LiteralPath $CadFile -PathType Leaf)) {
    throw "Required CAD file not found: $CadFile"
}
if (-not (Test-Path -LiteralPath $PreservedRvt -PathType Leaf)) {
    throw "Required preserved RVT file not found: $PreservedRvt"
}

$starterRte = Join-Path $repoRoot 'templates\reviteer-starter-metric.rte'
$beforeHashes = @{
    Cad = (Get-FileHash -LiteralPath $CadFile -Algorithm SHA256).Hash
    Rvt = (Get-FileHash -LiteralPath $PreservedRvt -Algorithm SHA256).Hash
    Rte = (Get-FileHash -LiteralPath $starterRte -Algorithm SHA256).Hash
}

$resolvedRelease = if ([IO.Path]::IsPathRooted($ReleaseRoot)) { $ReleaseRoot } else { Join-Path $repoRoot $ReleaseRoot }
$desktopDir = Join-Path $resolvedRelease 'desktop'
$smokeRunnerDir = Join-Path $resolvedRelease 'smoke-runner'
$resolvedOutput = if ([IO.Path]::IsPathRooted($OutputRvt)) { $OutputRvt } else { Join-Path $repoRoot $OutputRvt }

if ([IO.Path]::GetFullPath($resolvedOutput) -ieq [IO.Path]::GetFullPath($PreservedRvt)) {
    throw "Smoke output path must be separate from preserved RVT: $PreservedRvt"
}

if (-not $SkipPackage) {
    Write-Host 'Step 1: Packaging release desktop + Revit add-in...' -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'package-release.ps1') -OutputRoot $resolvedRelease
    if ($LASTEXITCODE -ne 0) { throw 'package-release.ps1 failed.' }
}

Write-Host 'Step 2: Building PackagedSmoke IPC host...' -ForegroundColor Cyan
& dotnet build (Join-Path $repoRoot 'tools\Reviteer.PackagedSmoke\Reviteer.PackagedSmoke.csproj') -c Release -o $smokeRunnerDir
if ($LASTEXITCODE -ne 0) { throw 'Reviteer.PackagedSmoke build failed.' }

$hostExe = Join-Path $smokeRunnerDir 'Reviteer.PackagedSmoke.exe'
$packagedExe = Join-Path $desktopDir 'Reviteer.Desktop.exe'
$shippedIndex = Join-Path $desktopDir 'wwwroot\index.html'
$shippedProfiles = Join-Path $desktopDir 'Profiles'
$shippedTemplates = Join-Path $desktopDir 'templates'

foreach ($required in @($hostExe, $packagedExe, $shippedIndex, (Join-Path $shippedProfiles 'metric-residential.reviteer-profile.json'), (Join-Path $shippedTemplates 'reviteer-starter-metric.rte'))) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Missing packaged smoke artifact: $required"
    }
}

Write-Host 'Step 3: Running headless shipped-UI + packaged-host smoke driver...' -ForegroundColor Cyan
$driverArgs = @(
    (Join-Path $PSScriptRoot 'smoke-desktop-driver.mjs'),
    '--index', $shippedIndex,
    '--host', $hostExe,
    '--cad', $CadFile,
    '--output', $resolvedOutput,
    '--profiles', $shippedProfiles,
    '--templates', $shippedTemplates
)
if ($RevitClosed) {
    $driverArgs += @('--revitClosed', '1')
}
& node @driverArgs
if ($LASTEXITCODE -ne 0) { throw 'Packaged desktop smoke driver failed.' }

$afterHashes = @{
    Cad = (Get-FileHash -LiteralPath $CadFile -Algorithm SHA256).Hash
    Rvt = (Get-FileHash -LiteralPath $PreservedRvt -Algorithm SHA256).Hash
    Rte = (Get-FileHash -LiteralPath $starterRte -Algorithm SHA256).Hash
}

foreach ($key in $beforeHashes.Keys) {
    if ($beforeHashes[$key] -ne $afterHashes[$key]) {
        throw "Preserved file '$key' was modified during smoke test!"
    }
}

Write-Host 'Packaged desktop smoke test PASSED and all preserved originals/template hashes matched.' -ForegroundColor Green
