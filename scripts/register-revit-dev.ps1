[CmdletBinding(DefaultParameterSetName = 'Register')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Register')][switch]$Register,
    [Parameter(Mandatory, ParameterSetName = 'Unregister')][switch]$Unregister,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidatePattern('^20\d{2}$')][string]$RevitVersion = '2027'
)
$ErrorActionPreference = 'Stop'
$manifestDirectory = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitVersion"
$manifestPath = Join-Path $manifestDirectory 'Reviteer.Dev.addin'
$stageDirectory = Join-Path $manifestDirectory 'Reviteer'
if ($Unregister) {
    Remove-Item -LiteralPath $manifestPath -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $stageDirectory -PathType Container) {
        Remove-Item -LiteralPath $stageDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }
    return
}
$framework = if ([int]$RevitVersion -ge 2027) { 'net10.0-windows' } else { 'net8.0-windows' }
$revitDirectory = Join-Path ${env:ProgramFiles} "Autodesk\Revit $RevitVersion"
if (-not (Test-Path -LiteralPath (Join-Path $revitDirectory 'RevitAPIUI.dll'))) { throw "Revit API assemblies not found in $revitDirectory" }
$project = Join-Path $PSScriptRoot '..\src\Reviteer.RevitBridge\Reviteer.RevitBridge.csproj'
& dotnet build $project --configuration $Configuration --framework $framework "-p:RevitApiDir=$revitDirectory"
if ($LASTEXITCODE -ne 0) { throw 'Revit bridge build failed.' }
$buildOutputDir = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\src\Reviteer.RevitBridge\bin\$Configuration\$framework"))
$builtAssembly = Join-Path $buildOutputDir 'Reviteer.RevitBridge.dll'
if (-not (Test-Path -LiteralPath $builtAssembly -PathType Leaf)) { throw "Build the Revit bridge first: $builtAssembly" }
New-Item -ItemType Directory -Path $manifestDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $stageDirectory -Force | Out-Null
$stagedAssembly = Join-Path $stageDirectory 'Reviteer.RevitBridge.dll'
try {
    Get-ChildItem -LiteralPath $buildOutputDir -File | Where-Object { $_.Extension -in '.dll', '.json', '.pdb' } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stageDirectory $_.Name) -Force
    }
}
catch [IO.IOException] {
    throw "Could not update staged add-in in $stageDirectory (is Autodesk Revit $RevitVersion currently open?). Close Revit and retry."
}
$xml = [xml]'<RevitAddIns><AddIn Type="Application"><Name>Reviteer Dev</Name><Assembly></Assembly><AddInId>D2C6B7A4-5E1F-4C3A-9B8D-7A0E4F2C1B65</AddInId><FullClassName>Reviteer.RevitBridge.ReviteerApplication</FullClassName><VendorId>RVTR</VendorId><VendorDescription>Reviteer development bridge</VendorDescription></AddIn></RevitAddIns>'
$xml.SelectSingleNode('//Assembly').InnerText = [string]$stagedAssembly
$xml.Save($manifestPath)
Write-Host "Registered $manifestPath -> $stagedAssembly"
