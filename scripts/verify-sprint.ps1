$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
. "$PSScriptRoot/scan-embedded-secrets.ps1"
$results = New-Object System.Collections.Generic.List[object]
function Check([string]$name, [scriptblock]$action) {
    Write-Host "`n--- $name ---"
    try { & $action; if ($LASTEXITCODE -ne 0) { throw "exit code $LASTEXITCODE" }; $results.Add([pscustomobject]@{Name=$name; Result='PASS'}) }
    catch { Write-Host "FAIL: $_" -ForegroundColor Red; $results.Add([pscustomobject]@{Name=$name; Result='FAIL'}) }
}
function Scan([string]$pattern, [string[]]$globs) {
    $args = @('--no-heading','--line-number','--with-filename','--color','never')
    foreach ($glob in $globs) { $args += @('-g',$glob) }
    $output = @(& rg @args -e $pattern -- src tests)
    $code = $LASTEXITCODE
    if ($code -gt 1) { throw "rg failed: $code" }
    $bad = @($output | Where-Object { $_ -notmatch '//\s*hygiene-ignore:\s*\S' })
    if ($bad.Count) { $bad | ForEach-Object { Write-Host $_ -ForegroundColor Red }; throw 'Static hygiene violations found.' }
    $global:LASTEXITCODE = 0
}
Check 'Static security, async and architecture' {
    Assert-NoEmbeddedSecrets -Paths @('.') -Globs @('!**/docs/**','!**/bin/**','!**/obj/**','!**/node_modules/**','!**/wwwroot/**','!**/TestResults/**')
    Scan '(\.Result\b|\.Wait\s*\(|Task\.WaitAll|File\.(ReadAll(Bytes|Text|Lines)|WriteAll(Bytes|Text|Lines))\b|UseShellExecute\s*=\s*true)' @('*.cs','!**/bin/**','!**/obj/**')
    Scan '\.GetAwaiter\s*\(\s*\)\s*\.GetResult\s*\(' @('src/Reviteer.Desktop/**/*.cs','!**/bin/**','!**/obj/**')
    Scan '(\beval\s*\(|dangerouslySetInnerHTML|tailwind\.config\.)' @('*.ts','*.tsx','!**/node_modules/**','!**/wwwroot/**')
    Scan '\bcreateContext\s*[<(]' @('*.ts','*.tsx','!**/node_modules/**','!**/wwwroot/**','!src/Reviteer.Desktop.UI/src/shared/ui/**')
}
Check 'Starter template manifest' { & powershell -ExecutionPolicy Bypass -File templates/verify-starter.ps1 }
Check 'dotnet format' { & dotnet format Reviteer.sln --verify-no-changes }
Push-Location 'src/Reviteer.Desktop.UI'
try {
    Check 'ESLint' { & npx eslint . }
    Check 'TypeScript' { & npx tsc --noEmit }
    Check 'Vitest' { & npx vitest run }
    Check 'Frontend build' { & npm run build }
} finally { Pop-Location }
Check 'Release clean build' { & dotnet build Reviteer.sln -c Release --no-incremental }
Check 'Full .NET tests' {
    & dotnet test Reviteer.sln -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "exit code $LASTEXITCODE" }
    # Test-only: stamp a reserved .invalid gateway host so Release-pinned managed-AI tests can run. The product build keeps an empty URL.
    & dotnet test src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj -c Release -p:ManagedAiGatewayDefaultUrl=https://proxy.reviteer.invalid
}
Write-Host "`n========== Gate 2 Sign-Off Summary =========="
Write-Host "UTC: $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ss'))"
foreach ($result in $results) { Write-Host "- $($result.Name): $($result.Result)" }
if (@($results | Where-Object Result -eq 'FAIL').Count) { Write-Host 'Overall: FAIL'; exit 1 }
Write-Host 'Overall: PASS' -ForegroundColor Green
exit 0
