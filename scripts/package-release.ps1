[CmdletBinding()]
param(
    [string]$OutputRoot = 'artifacts/release',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$SkipUiBuild
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$resolvedRoot = if ([IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot } else { Join-Path $repoRoot $OutputRoot }
$desktopOut = Join-Path $resolvedRoot 'desktop'
$addinRoot = Join-Path $resolvedRoot 'revit-addin'

Write-Host '1. Verifying starter template manifest...' -ForegroundColor Cyan
& powershell -ExecutionPolicy Bypass -File (Join-Path $repoRoot 'templates\verify-starter.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Starter template verification failed.' }

if (-not $SkipUiBuild) {
    Write-Host '2. Building shipped frontend bundle (src/Reviteer.Desktop/wwwroot)...' -ForegroundColor Cyan
    Push-Location (Join-Path $repoRoot 'src\Reviteer.Desktop.UI')
    try {
        & npm run build
        if ($LASTEXITCODE -ne 0) { throw 'Frontend production build failed.' }
    }
    finally {
        Pop-Location
    }
}

Write-Host "3. Publishing Reviteer.Desktop ($Configuration) -> $desktopOut..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $desktopOut) { Remove-Item -LiteralPath $desktopOut -Recurse -Force }
& dotnet publish (Join-Path $repoRoot 'src\Reviteer.Desktop\Reviteer.Desktop.csproj') -c $Configuration -o $desktopOut --no-self-contained
if ($LASTEXITCODE -ne 0) { throw 'Reviteer.Desktop publish failed.' }

foreach ($required in @(
    'Reviteer.Desktop.exe',
    'wwwroot\index.html',
    'Profiles\metric-residential.reviteer-profile.json',
    'templates\reviteer-starter-metric.rte'
)) {
    $path = Join-Path $desktopOut $required
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Packaged desktop is missing required asset: $path"
    }
}

Write-Host '4. Packaging Reviteer.RevitBridge add-ins for installed Revit versions...' -ForegroundColor Cyan
if (Test-Path -LiteralPath $addinRoot) { Remove-Item -LiteralPath $addinRoot -Recurse -Force }
$bridgeProject = Join-Path $repoRoot 'src\Reviteer.RevitBridge\Reviteer.RevitBridge.csproj'
$packagedVersions = @()
foreach ($version in @('2027', '2026', '2025')) {
    $revitDir = Join-Path ${env:ProgramFiles} "Autodesk\Revit $version"
    if (-not (Test-Path -LiteralPath (Join-Path $revitDir 'RevitAPIUI.dll'))) {
        continue
    }

    $tfm = if ([int]$version -ge 2027) { 'net10.0-windows' } else { 'net8.0-windows' }
    $versionOut = Join-Path $addinRoot $version
    & dotnet publish $bridgeProject -c $Configuration -f $tfm "-p:RevitApiDir=$revitDir" -o $versionOut --no-self-contained
    if ($LASTEXITCODE -ne 0) { throw "Reviteer.RevitBridge publish failed for Revit $version." }

    $assemblyPath = Join-Path $versionOut 'Reviteer.RevitBridge.dll'
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw "Missing packaged RevitBridge assembly: $assemblyPath"
    }

    $manifestXml = [xml]'<RevitAddIns><AddIn Type="Application"><Name>Reviteer</Name><Assembly></Assembly><AddInId>F8B5F81E-1B03-4975-BA5F-FF3E88D15F26</AddInId><FullClassName>Reviteer.RevitBridge.ReviteerApplication</FullClassName><VendorId>RVTR</VendorId><VendorDescription>Reviteer CAD-to-Revit bridge</VendorDescription></AddIn></RevitAddIns>'
    $manifestXml.SelectSingleNode('//Assembly').InnerText = [string]$assemblyPath
    $manifestXml.Save((Join-Path $versionOut 'Reviteer.addin'))
    $packagedVersions += $version
}

Write-Host "Packaged desktop: $desktopOut" -ForegroundColor Green
if ($packagedVersions.Count -gt 0) {
    Write-Host "Packaged Revit add-ins: $($packagedVersions -join ', ') -> $addinRoot" -ForegroundColor Green
}
else {
    Write-Warning 'No local Autodesk Revit 2025-2027 API assemblies detected; skipped RevitBridge packaging.'
}
