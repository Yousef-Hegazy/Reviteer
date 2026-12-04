param([string]$BaseRef = 'HEAD')
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
. "$PSScriptRoot/scan-embedded-secrets.ps1"
function Run($exe, [string[]]$arguments) {
    Write-Host "> $exe $($arguments -join ' ')"
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}
function Scan([string[]]$files, [string]$pattern) {
    if (!$files.Count) { return }
    $output = @(& rg --no-heading --line-number --with-filename --color never -e $pattern -- @files)
    $code = $LASTEXITCODE
    if ($code -gt 1) { throw "rg failed with exit code $code" }
    $violations = @($output | Where-Object { $_ -notmatch '//\s*hygiene-ignore:\s*\S' })
    if ($violations.Count) { $violations | ForEach-Object { Write-Host $_ -ForegroundColor Red }; throw 'Static hygiene violations found.' }
}
try {
    if (!(Get-Command git -ErrorAction SilentlyContinue) -or !(Get-Command rg -ErrorAction SilentlyContinue)) { throw 'git and rg are required.' }
    $ErrorActionPreference = 'Continue'
    & git rev-parse --is-inside-work-tree 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Gate 1 requires a Git working tree; changed files cannot be determined.' }
    & git rev-parse --verify "$BaseRef^{commit}" 2>$null | Out-Null
    $hasBase = $LASTEXITCODE -eq 0
    $ErrorActionPreference = 'Stop'
    if (!$hasBase -and $BaseRef -ne 'HEAD') { throw "BaseRef '$BaseRef' is not a commit." }
    $files = @()
    if ($hasBase) { $files += @(git diff --name-only --diff-filter=ACMR "$BaseRef" --); if ($LASTEXITCODE -ne 0) { throw 'git diff failed.' } }
    else { $files += @(git diff --cached --name-only --diff-filter=ACMR --); if ($LASTEXITCODE -ne 0) { throw 'git diff failed.' } }
    $files += @(git ls-files --others --exclude-standard); if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
    $files = @($files | ForEach-Object { $_ -replace '\\','/' } | Where-Object { $_ -and $_ -notmatch '(^|/)(docs|bin|obj|node_modules|wwwroot|TestResults)/' -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Sort-Object -Unique)
    $cs = @($files | Where-Object { $_ -match '\.cs$' })
    $ts = @($files | Where-Object { $_ -match '\.tsx?$' })
    if ($files.Count) { Assert-NoEmbeddedSecrets -Paths $files }
    Scan $cs '(\.Result\b|\.Wait\s*\(|Task\.WaitAll|File\.(ReadAll(Bytes|Text|Lines)|WriteAll(Bytes|Text|Lines))\b|UseShellExecute\s*=\s*true)'
    Scan @($cs | Where-Object { $_ -match '^src/Reviteer\.Desktop/' }) '\.GetAwaiter\s*\(\s*\)\s*\.GetResult\s*\('
    Scan $ts '(\beval\s*\(|dangerouslySetInnerHTML|tailwind\.config\.)'
    Scan @($ts | Where-Object { $_ -notmatch '^src/Reviteer\.Desktop\.UI/src/shared/ui/' }) '\bcreateContext\s*[<(]'
    foreach ($file in @($cs + $ts)) {
        if ($file -notmatch '(^|/)generated\.ts$|^src/Reviteer\.Desktop\.UI/src/shared/ui/') {
            $count = (Get-Content -LiteralPath $file | Measure-Object -Line).Lines
            if ($count -gt 400) { Write-Warning "$file has $count lines (limit: 400)." }
        }
    }
    foreach ($script in @($files | Where-Object { $_ -match '^scripts/.*\.ps1$' })) {
        $parseErrors = $null
        [System.Management.Automation.Language.Parser]::ParseFile($script, [ref]$null, [ref]$parseErrors) | Out-Null
        if ($parseErrors.Count) { throw "PowerShell syntax errors in ${script}: $($parseErrors.Message -join '; ')" }
    }
    $dotnetChanged = @($files | Where-Object { $_ -match '\.(cs|csproj)$|(^|/)Directory\.[^/]*\.props$' })
    if ($dotnetChanged.Count) {
        if ($cs.Count) { Run dotnet (@('format','Reviteer.sln','--verify-no-changes','--include') + $cs) }
        $full = @($dotnetChanged | Where-Object { $_ -match '(^|/)Directory\.[^/]*\.props$|^src/Reviteer\.Contracts/' }).Count -gt 0
        $projects = @($dotnetChanged | Where-Object { $_ -match '\.csproj$' })
        foreach ($file in $cs) {
            if ($file -match '^(src|tests|tools)/([^/]+)/') { $project = "$($Matches[1])/$($Matches[2])/$($Matches[2]).csproj"; if (Test-Path -LiteralPath $project) { $projects += $project } }
        }
        if ($full -or !$projects.Count) { Run dotnet @('build','Reviteer.sln') }
        else { foreach ($project in @($projects | Sort-Object -Unique)) { Run dotnet @('build',$project) } }
        $tests = @()
        if ($full -or @($dotnetChanged | Where-Object { $_ -match '^src/Reviteer\.(GeometryEngine|Ingestion|Contracts|Standards|Enrichment)/' }).Count) { $tests += 'Geometry','Golden' }
        if ($full -or @($dotnetChanged | Where-Object { $_ -match '^src/Reviteer\.RevitBridge/' }).Count) { $tests += 'Revit' }
        foreach ($file in $dotnetChanged) { if ($file -match '^tests/Reviteer\.Tests\.([^/]+)/') { $tests += $Matches[1] } }
        foreach ($test in @($tests | Sort-Object -Unique)) { Run dotnet @('test',"tests/Reviteer.Tests.$test/Reviteer.Tests.$test.csproj") }
        if ($full -or @($dotnetChanged | Where-Object { $_ -match '^src/Reviteer\.Desktop/' }).Count) {
            Run dotnet @('test','src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj')
        }
    }
    $ui = @($files | Where-Object { $_ -match '^src/Reviteer\.Desktop\.UI/' })
    if ($ui.Count) {
        Push-Location 'src/Reviteer.Desktop.UI'
        try {
            $uiTs = @($ui | Where-Object { $_ -match '\.tsx?$' } | ForEach-Object { $_.Substring('src/Reviteer.Desktop.UI/'.Length) })
            $uiRelated = @($ui | ForEach-Object { $_.Substring('src/Reviteer.Desktop.UI/'.Length) })
            if ($uiTs.Count) { Run npx (@('eslint') + $uiTs) }
            Run npx @('tsc','--noEmit')
            Run npx (@('vitest','related') + $uiRelated + @('--run','--passWithNoTests'))
        } finally { Pop-Location }
    }
    Write-Host 'Gate 1 PASS: changed-file hygiene and applicable targeted checks passed.' -ForegroundColor Green
    exit 0
} catch { Write-Host "Gate 1 FAIL: $_" -ForegroundColor Red; exit 1 }

