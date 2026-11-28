$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$uiDir = Join-Path $repoRoot 'src\Reviteer.Desktop.UI'
$desktopProject = Join-Path $repoRoot 'src\Reviteer.Desktop\Reviteer.Desktop.csproj'

$viteProcess = $null
$previousDevUrl = $env:REVITEER_DEV_URL

try {
    Write-Host 'Starting Vite dev server on http://localhost:5173...' -ForegroundColor Cyan
    $viteProcess = Start-Process `
        -FilePath 'cmd.exe' `
        -ArgumentList '/c', 'npm', 'run', 'dev', '--', '--port', '5173', '--strictPort' `
        -WorkingDirectory $uiDir `
        -NoNewWindow `
        -PassThru

    $env:REVITEER_DEV_URL = 'http://localhost:5173'
    Write-Host 'Launching Reviteer.Desktop (DEBUG HMR)...' -ForegroundColor Cyan
    & dotnet run --project $desktopProject
}
finally {
    if ($null -eq $previousDevUrl) {
        Remove-Item Env:REVITEER_DEV_URL -ErrorAction SilentlyContinue
    }
    else {
        $env:REVITEER_DEV_URL = $previousDevUrl
    }

    if ($null -ne $viteProcess -and -not $viteProcess.HasExited) {
        Write-Host 'Stopping Vite dev server...' -ForegroundColor Yellow
        & taskkill /PID $viteProcess.Id /T /F *> $null
    }
}
