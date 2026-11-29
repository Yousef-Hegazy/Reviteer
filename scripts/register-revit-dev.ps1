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
if ($Unregister) {
    Remove-Item -LiteralPath $manifestPath -Force -ErrorAction SilentlyContinue
    return
}
$framework = if ([int]$RevitVersion -ge 2027) { 'net10.0-windows' } else { 'net8.0-windows' }
$revitDirectory = Join-Path ${env:ProgramFiles} "Autodesk\Revit $RevitVersion"
if (-not (Test-Path -LiteralPath (Join-Path $revitDirectory 'RevitAPIUI.dll'))) { throw "Revit API assemblies not found in $revitDirectory" }
$project = Join-Path $PSScriptRoot '..\src\Reviteer.RevitBridge\Reviteer.RevitBridge.csproj'
& dotnet build $project --configuration $Configuration --framework $framework "-p:RevitApiDir=$revitDirectory"
if ($LASTEXITCODE -ne 0) { throw 'Revit bridge build failed.' }
$assembly = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\src\Reviteer.RevitBridge\bin\$Configuration\$framework\Reviteer.RevitBridge.dll"))
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw "Build the Revit bridge first: $assembly" }
New-Item -ItemType Directory -Path $manifestDirectory -Force | Out-Null
$xml = [xml]'<RevitAddIns><AddIn Type="Application"><Name>Reviteer Dev</Name><Assembly></Assembly><AddInId>F8B5F81E-1B03-4975-BA5F-FF3E88D15F26</AddInId><FullClassName>Reviteer.RevitBridge.ReviteerApplication</FullClassName><VendorId>RVTR</VendorId><VendorDescription>Reviteer development bridge</VendorDescription></AddIn></RevitAddIns>'
$xml.RevitAddIns.AddIn.Assembly = $assembly
$xml.Save($manifestPath)
Write-Host "Registered $manifestPath"
