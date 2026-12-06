[CmdletBinding()]
param(
    [Parameter(Mandatory)][hashtable]$RevitApiDirectories,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')][string]$Version,
    [Parameter(Mandatory)][string]$Compiler
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$compilerPath = (Get-Item -LiteralPath $Compiler).FullName
$targets = @(
    @{ Year = 2025; Runtime = 'net8.0-windows' }
    @{ Year = 2025; Runtime = 'net10.0-windows' }
    @{ Year = 2026; Runtime = 'net8.0-windows' }
    @{ Year = 2026; Runtime = 'net10.0-windows' }
    @{ Year = 2027; Runtime = 'net10.0-windows' }
)

foreach ($target in $targets) {
    $key = "$($target.Year)/$($target.Runtime)"
    $directory = $RevitApiDirectories[$key]
    if (-not $directory) { throw "Provide a Revit installation or API directory for $key." }
    $target.ApiDirectory = (Get-Item -LiteralPath $directory).FullName
    $api = Get-Item -LiteralPath (Join-Path $target.ApiDirectory 'RevitAPI.dll')
    $null = Get-Item -LiteralPath (Join-Path $target.ApiDirectory 'RevitAPIUI.dll')
    $runtime = if ($target.Year -eq 2027 -or $api.VersionInfo.FileMinorPart -ge 5) {
        'net10.0-windows'
    } else {
        'net8.0-windows'
    }
    if ($api.VersionInfo.FileMajorPart -ne ($target.Year - 2000) -or $runtime -ne $target.Runtime) {
        throw "RevitAPI.dll version $($api.VersionInfo.FileVersion) does not match $key."
    }
}

function Invoke-BuildStep([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable failed with exit code $LASTEXITCODE." }
}

# Optional code signing. Set REVITEER_SIGN_THUMBPRINT to a certificate thumbprint in the
# current user/machine store; REVITEER_SIGN_TIMESTAMP_URL overrides the RFC 3161 timestamp server.
$signThumbprint = $env:REVITEER_SIGN_THUMBPRINT
$signTimestamp = if ($env:REVITEER_SIGN_TIMESTAMP_URL) { $env:REVITEER_SIGN_TIMESTAMP_URL } else { 'http://timestamp.digicert.com' }
$signTool = $null
if ($signThumbprint) {
    if ($signThumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw 'REVITEER_SIGN_THUMBPRINT must be a 40-character SHA-1 thumbprint.' }
    $signTool = if ($env:REVITEER_SIGNTOOL) { $env:REVITEER_SIGNTOOL } else { (Get-Command signtool.exe -ErrorAction Stop).Source }
} else {
    Write-Warning 'REVITEER_SIGN_THUMBPRINT is not set; the installer and binaries will be UNSIGNED.'
}

function Get-SignArguments([string[]]$Files) {
    @('sign', '/sha1', $signThumbprint, '/fd', 'SHA256', '/tr', $signTimestamp, '/td', 'SHA256') + $Files
}

$stage = Join-Path $root "artifacts/installer/$([guid]::NewGuid())"
$desktop = Join-Path $stage 'desktop'
Push-Location $root
try {
    Invoke-BuildStep powershell @('-ExecutionPolicy', 'Bypass', '-File', 'templates/verify-starter.ps1')
    Push-Location 'src/Reviteer.Desktop.UI'
    try {
        Invoke-BuildStep npm @('ci')
        Invoke-BuildStep npm @('run', 'build')
    } finally {
        Pop-Location
    }

    Invoke-BuildStep dotnet @('publish', 'src/Reviteer.Desktop/Reviteer.Desktop.csproj',
        '-c', 'Release', '-r', 'win-x64', '--no-self-contained', '-o', $desktop)
    foreach ($asset in @('Reviteer.Desktop.exe', 'wwwroot/index.html', 'Profiles/metric-residential.reviteer-profile.json',
            'templates/reviteer-starter-metric.rte')) {
        if (-not (Test-Path -LiteralPath (Join-Path $desktop $asset) -PathType Leaf)) {
            throw "Desktop publish is missing $asset."
        }
    }

    foreach ($target in $targets) {
        $destination = Join-Path $stage "bridge/$($target.Year)/$($target.Runtime)"
        Invoke-BuildStep dotnet @('publish', 'src/Reviteer.RevitBridge/Reviteer.RevitBridge.csproj',
            '-c', 'Release', '-f', $target.Runtime, "--property:RevitApiDir=$($target.ApiDirectory)",
            '--no-self-contained', '-o', $destination)
        if (-not (Test-Path -LiteralPath (Join-Path $destination 'Reviteer.RevitBridge.dll') -PathType Leaf)) {
            throw "Bridge publish is missing Reviteer.RevitBridge.dll in $destination."
        }
    }

    $compilerArgs = @("/DPayloadRoot=$stage", "/DReleaseVersion=$Version")
    if ($signTool) {
        $binaries = @(Get-ChildItem -Path $stage -Recurse -File |
            Where-Object { $_.Name -like 'Reviteer*.exe' -or $_.Name -like 'Reviteer*.dll' } |
            ForEach-Object FullName)
        Invoke-BuildStep $signTool (Get-SignArguments $binaries)
        # Inno Setup signs the setup and uninstaller through this named tool; $f is the file.
        $signCommand = "`"$signTool`" sign /sha1 $signThumbprint /fd SHA256 /tr $signTimestamp /td SHA256 `$f"
        $compilerArgs += @('/DSignToolName=reviteersign', "/Sreviteersign=$signCommand")
    }

    $output = Join-Path $stage 'setup'
    Invoke-BuildStep $compilerPath ($compilerArgs + @("/O$output", (Join-Path $PSScriptRoot 'Reviteer.iss')))
    $setup = Get-Item -LiteralPath (Join-Path $output "Reviteer-Setup-$Version.exe")
    if ($setup.Length -ge 120000000) { throw "Installer exceeds the 120 MB limit ($($setup.Length) bytes)." }
    if ($signTool) { Invoke-BuildStep $signTool @('verify', '/pa', $setup.FullName) }
    Write-Host "Installer at $($setup.FullName) ($($setup.Length) bytes)."
} finally {
    Pop-Location
}
