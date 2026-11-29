$ErrorActionPreference = 'Stop'
$manifestPath = Join-Path $PSScriptRoot 'starter-manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'Starter template manifest is missing.' }
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
foreach ($field in @('file', 'sha256', 'license', 'copyright', 'source')) {
    if ([string]::IsNullOrWhiteSpace([string]$manifest.$field)) { throw "Missing manifest field: $field" }
}
if ($manifest.file -ne [IO.Path]::GetFileName($manifest.file) -or $manifest.file -notmatch '^[a-zA-Z0-9_-]+\.rte$') { throw 'Invalid template filename.' }
if ($manifest.license -cnotin @('MIT', 'Apache-2.0', 'BSD-3-Clause', 'BSL-1.0')) { throw 'Template license is not approved.' }
if ($manifest.sha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Invalid SHA-256 digest.' }
$template = Join-Path $PSScriptRoot $manifest.file
if (-not (Test-Path -LiteralPath $template -PathType Leaf)) { throw 'Starter template is missing.' }
if ((Get-Item -LiteralPath $template).Length -eq 0) { throw 'Starter template is empty.' }
if ((Get-FileHash -LiteralPath $template -Algorithm SHA256).Hash -ne $manifest.sha256) { throw 'Starter template SHA-256 mismatch.' }
Write-Host 'Starter template manifest and digest verified; provenance and license require review.'
