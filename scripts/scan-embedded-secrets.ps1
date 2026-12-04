# Report locations only. Matched credential text must never reach gate logs.
function Assert-NoEmbeddedSecrets {
    param([Parameter(Mandatory)][string[]]$Paths, [string[]]$Globs = @())
    $pattern = '(sk-[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{22,}|AIza[A-Za-z0-9_-]{30,}|AKIA[A-Z0-9]{16}|-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----)'
    $arguments = @('--no-config','--no-heading','--line-number','--with-filename','--color','never','--only-matching','--replace','[redacted credential pattern]')
    foreach ($glob in $Globs) { $arguments += @('--glob', $glob) }
    $locations = @(& rg @arguments -e $pattern -- @Paths)
    $code = $LASTEXITCODE
    if ($code -gt 1) { throw "Credential scan failed with exit code $code." }
    if ($locations.Count) {
        $locations | Sort-Object -Unique | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        throw 'Possible embedded credentials found.'
    }
}
