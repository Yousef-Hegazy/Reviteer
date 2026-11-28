param([switch]$DryRun)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
function GhJson([string[]]$arguments) {
    $data = & gh @arguments
    if ($LASTEXITCODE -ne 0) { throw "gh $($arguments -join ' ') failed ($LASTEXITCODE)." }
    return ($data | ConvertFrom-Json)
}
function Field($body, $name) {
    $match = [regex]::Match([string]$body, "(?im)^\s*(?:[-*]\s*)?(?:\*\*)?$([regex]::Escape($name)):(?:\*\*)?\s*(.*?)\s*$")
    if ($match.Success) { return $match.Groups[1].Value.Trim().Trim('`') }
    return ''
}
function Cell($value) { return (([string]$value -replace '\|','\|' -replace '[\r\n]+',' ').Trim()) }
function Sprint($issue) { if ($null -ne $issue.milestone) { return $issue.milestone.title }; return 'No milestone' }
function Labels($issue) { return @($issue.labels | ForEach-Object { $_.name }) }
function Meta($issue) {
    $labels = @(Labels $issue)
    $model = @($labels | Where-Object { $_ -like 'model:*' }) -join ', '
    $reason = @($labels | Where-Object { $_ -like 'reasoning:*' }) -join ', '
    return "$model $reason".Trim()
}
try {
    if (!(Get-Command gh -ErrorAction SilentlyContinue)) { if ($DryRun) { Write-Host 'Dry run: gh unavailable; no remote data or files changed.'; exit 0 }; throw 'gh CLI is required.' }
    $ErrorActionPreference = 'Continue'
    & gh auth status 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) { if ($DryRun) { Write-Host 'Dry run: gh is not authenticated; no remote data or files changed.'; exit 0 }; throw 'gh authentication required: run gh auth login.' }
    $repo = & gh repo view --json nameWithOwner --jq .nameWithOwner 2>$null
    if ($LASTEXITCODE -ne 0 -or !$repo) { if ($DryRun) { Write-Host 'Dry run: no GitHub repository detected; no remote data or files changed.'; exit 0 }; throw 'Could not detect remote GitHub repository.' }
    $ErrorActionPreference = 'Stop'
    # Slurp paginated responses into one array to retain all issues and milestones.
    $issues = @(GhJson @('api','--paginate','--slurp',"repos/$repo/issues?state=all&per_page=100") | ForEach-Object { $_ } | Where-Object { $null -eq $_.pull_request })
    $milestones = @(GhJson @('api','--paginate','--slurp',"repos/$repo/milestones?state=all&per_page=100") | ForEach-Object { $_ })
    $stories = @($issues | Where-Object { (Labels $_) -contains 'type:story' })
    $epics = @($issues | Where-Object { (Labels $_) -contains 'type:epic' })
    $masters = @($issues | Where-Object { (Labels $_) -contains 'type:master' })
    if ($masters.Count -ne 1) { throw "Expected exactly one type:master issue; found $($masters.Count)." }
    $byNumber = @{}; foreach ($issue in $issues) { $byNumber[[int]$issue.number] = $issue }
    $rows = foreach ($story in $stories) {
        $labels = @(Labels $story)
        $deps = Field $story.body 'Depends on'
        $blocked = @([regex]::Matches($deps, '#(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Where-Object { !$byNumber.ContainsKey($_) -or $byNumber[$_].state -ne 'closed' })
        $status = if ($story.state -eq 'closed') { 'CLOSED' } elseif ($labels -contains 'needs:figma-link' -and $labels -notcontains 'design:approved') { 'NEEDS FIGMA LINK' } elseif (!$deps) { 'BLOCKED (missing Depends on)' } elseif ($blocked.Count) { 'BLOCKED (' + (($blocked | ForEach-Object { "#$_" }) -join ', ') + ')' } else { 'READY' }
        [pscustomobject]@{ Issue=$story; Sprint=(Sprint $story); Status=$status; Model=(Meta $story); Requirements=(Field $story.body 'Requirements'); Owned=(Field $story.body 'Owned Paths'); Conflict=(Field $story.body 'Do NOT Run Concurrently With'); Grep=(Field $story.body 'Grep Command') }
    }
    $open = @($rows | Where-Object { $_.Issue.state -eq 'open' } | Sort-Object Sprint, @{Expression={$_.Issue.number}})
    $ready = @($open | Where-Object Status -eq 'READY')
    $closed = @($rows | Where-Object { $_.Issue.state -eq 'closed' })
    $active = @($milestones | Where-Object state -eq 'open' | Sort-Object @{Expression={if ($_.due_on) {$_.due_on} else {'9999'}}}, title | Select-Object -First 1)
    $activeName = if ($active.Count) { $active[0].title } else { 'None' }
    $q = New-Object System.Collections.Generic.List[string]
    $q.Add('# Agent Queue'); $q.Add(''); $q.Add("Updated UTC: $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ss'))")
    $q.Add("Open Stories: $($open.Count) | Ready Stories: $($ready.Count) | Needs Figma Link: $(@($open | Where-Object Status -eq 'NEEDS FIGMA LINK').Count) | Closed Stories: $($closed.Count) | Active Sprint: $activeName")
    $q.Add(''); $q.Add('## Next Up (Ready to Execute — Parallel-Safe View)'); $q.Add(''); $q.Add('| Issue | Sprint | Title | Model & Reasoning | Requirements (FR/NFR/SEC) | Owned Paths | Do NOT Run With | Status |'); $q.Add('| --- | --- | --- | --- | --- | --- | --- | --- |')
    foreach ($r in $ready) { $q.Add("| [#$($r.Issue.number)]($($r.Issue.html_url)) | $(Cell $r.Sprint) | $(Cell $r.Issue.title) | $(Cell $r.Model) | $(Cell $r.Requirements) | $(Cell $r.Owned) | $(Cell $r.Conflict) | $($r.Status) |") }
    $q.Add(''); $q.Add('## Surgical Grep Commands for Ready Stories'); $q.Add('')
    foreach ($r in $ready) { $q.Add(('- #{0}: `{1}`' -f $r.Issue.number, $r.Grep)) }
    $q.Add(''); $q.Add('## Full Open Backlog by Sprint')
    foreach ($group in ($open | Group-Object Sprint)) { $q.Add(''); $q.Add("### $($group.Name)"); foreach ($r in $group.Group) { $q.Add(('- [#{0}]({1}) {2} — {3}; {4}; Requirements: {5}; Owned Paths: {6}; Do NOT Run With: {7}; Grep Command: `{8}`' -f $r.Issue.number,$r.Issue.html_url,$r.Issue.title,$r.Status,$r.Model,$r.Requirements,$r.Owned,$r.Conflict,$r.Grep)) } }
    $q.Add(''); $q.Add('## Verification'); $q.Add(''); $q.Add('- Gate 1: `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`'); $q.Add('- Gate 2: `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1`')
    $percent = if ($stories.Count) { [math]::Round(100 * $closed.Count / $stories.Count) } else { 0 }
    $filled = [int][math]::Floor($percent / 10)
    $m = New-Object System.Collections.Generic.List[string]
    $m.Add('# Reviteer MASTER'); $m.Add(''); $m.Add("Progress: [$('█' * $filled)$('░' * (10 - $filled))] $percent% ($($closed.Count)/$($stories.Count) stories)"); $m.Add(''); $m.Add('| Sprint Milestone | Epic Issue | Stories Done / Total | Gate 2 Status | State |'); $m.Add('| --- | --- | --- | --- | --- |')
    $sprintNames = @(@($milestones | ForEach-Object title) + @($rows | ForEach-Object Sprint) + @($epics | ForEach-Object { Sprint $_ }) | Sort-Object -Unique)
    foreach ($sprint in $sprintNames) {
        $sprintStories = @($rows | Where-Object Sprint -eq $sprint); $done = @($sprintStories | Where-Object { $_.Issue.state -eq 'closed' }).Count
        $sprintEpics = @($epics | Where-Object { (Sprint $_) -eq $sprint })
        if (!$sprintEpics.Count) { $m.Add("| $(Cell $sprint) | None | $done / $($sprintStories.Count) | Not recorded | No epic |") }
        foreach ($epic in $sprintEpics) { $gate = Field $epic.body 'Gate 2 Status'; if (!$gate) { $gate = 'Not recorded' }; $m.Add("| $(Cell $sprint) | [#$($epic.number)]($($epic.html_url)) | $done / $($sprintStories.Count) | $(Cell $gate) | $($epic.state) |") }
    }
    $m.Add(''); $m.Add('## Last 5 completed stories')
    foreach ($r in @($closed | Sort-Object { $_.Issue.closed_at } -Descending | Select-Object -First 5)) { $m.Add("- [#$($r.Issue.number)]($($r.Issue.html_url)) $(Cell $r.Issue.title) — $($r.Model); Requirements: $($r.Requirements); Parallel conflict: $($r.Conflict)") }
    $m.Add(''); $m.Add('## Next 5 queued stories')
    foreach ($r in @($open | Select-Object -First 5)) { $m.Add("- [#$($r.Issue.number)]($($r.Issue.html_url)) $(Cell $r.Issue.title) — $($r.Status); $($r.Model); Requirements: $($r.Requirements); Parallel conflict: $($r.Conflict)") }
    if ($DryRun) { Write-Host "Dry run for ${repo}: no files or issues changed."; Write-Host ($q -join "`n"); Write-Host ($m -join "`n"); exit 0 }
    # Update the remote first; never overwrite the local queue on a failed remote update.
    $temp = [IO.Path]::GetTempFileName()
    try { [IO.File]::WriteAllText($temp, ($m -join "`n"), (New-Object System.Text.UTF8Encoding($false))); & gh issue edit $masters[0].number --repo $repo --body-file $temp; if ($LASTEXITCODE -ne 0) { throw 'MASTER issue update failed.' } } finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    [IO.File]::WriteAllText((Join-Path (Get-Location) 'AGENT_QUEUE.md'), ($q -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Updated MASTER #$($masters[0].number) and AGENT_QUEUE.md for $repo."
    exit 0
} catch { Write-Host "GitHub sync failed: $_" -ForegroundColor Red; exit 1 }

