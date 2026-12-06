param(
    [switch]$DryRun,
    [int[]]$UpdateRequirementsFor = @()
)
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
function Cell($value) { return (([string]$value -replace '(?i)<br\s*/?>',' ' -replace '[\r\n]+',' ' -replace '\|','/' -replace '\s+',' ').Trim()) }
function Sprint($issue) { if ($null -ne $issue.milestone) { return $issue.milestone.title }; return 'No milestone' }
function Labels($issue) { return @($issue.labels | ForEach-Object { $_.name }) }
function Meta($issue) {
    $labels = @(Labels $issue)
    $model = if ($labels -match '^model:gemini') { 'Gemini' } elseif ($labels -match '^model:codex') { 'Codex' } elseif ($labels -match '^model:sonnet') { 'Sonnet' } elseif ($labels -match '^model:haiku') { 'Haiku' } else { '—' }
    $reason = @($labels | Where-Object { $_ -like 'reasoning:*' } | Select-Object -First 1)
    $level = if ($reason.Count) { switch ($reason[0]) { 'reasoning:medium' { 'Med' } 'reasoning:high' { 'High' } 'reasoning:low' { 'Low' } default { ($reason[0] -replace '^reasoning:','') } } } else { '' }
    return "$model · $level".Trim(' ', '·')
}
function LockText($value) {
    $text = ([string]$value -replace '\s*\(.*$', '').Trim()
    if ($text -match '(?i)^all.*sprint\s*(\d+)') { return "ALL Sprint $($Matches[1])" }
    $numbers = @([regex]::Matches($text, '#\d+') | ForEach-Object { $_.Value })
    if ($numbers.Count) { return ($numbers -join ', ') }
    if ($text -match '^(?i:none)$') { return 'None' }
    if (!$text) { return 'Unknown' }
    return (Cell $text)
}
function IssueLink($issue) { return ('[#{0}]({1})' -f $issue.number, $issue.html_url) }
function ShortPaths($value) { return (Cell ((@(([string]$value -split ',') | ForEach-Object { $_.Trim().Trim('`') -replace '^src/Reviteer\.Desktop\.UI/src/','UI/' -replace '^src/','' })) -join ', ')) }

function Get-QueueRequirements([string]$queuePath) {
    $requirements = @{}
    if (Test-Path -LiteralPath $queuePath -PathType Leaf) {
        foreach ($line in Get-Content -LiteralPath $queuePath -Encoding UTF8) {
            if ($line -notmatch '^\|\s*\[#(\d+)\]') { continue }
            $issueNumber = [int]$Matches[1]
            $cells = $line.Split('|')
            if ($cells.Count -ne 9 -or $requirements.ContainsKey($issueNumber)) {
                throw "Cannot verify the existing Req cell for #$issueNumber. Fix the queue row before syncing."
            }
            $requirements[$issueNumber] = $cells[5].Trim()
        }
        if ($requirements.Count -eq 0) { throw 'Cannot verify Req cells in the existing agent queue.' }
    }
    return $requirements
}

function Confirm-QueueRequirements($rows, [hashtable]$existing, [int[]]$approvedUpdates) {
    $idPattern = '(?i)\b(?:FR|NFR|SEC)-\d+\b'
    $seen = @{}
    $conflicts = foreach ($row in $rows) {
        $number = [int]$row.Issue.number
        $seen[$number] = $true
        $ids = @([regex]::Matches($row.Requirements, $idPattern) | ForEach-Object { $_.Value })
        $row.RequirementCell = $ids -join ', '
        $hasExisting = $existing.ContainsKey($number)
        if ($hasExisting -and $existing[$number] -ceq $row.RequirementCell) { continue }
        if ($row.Requirements -notmatch "^$idPattern(?:\s*,\s*$idPattern)*$") {
            "#$number must list valid, comma-separated requirement IDs in GitHub."
        } elseif ($hasExisting -and $number -notin $approvedUpdates) {
            "#$number Req would change from '$($existing[$number])' to '$($row.RequirementCell)'. Use -UpdateRequirementsFor $number for an intentional change."
        }
    }
    $missing = foreach ($number in $existing.Keys) {
        if (!$seen.ContainsKey($number)) { "#$number disappeared from the GitHub story list. Its queue row would be removed." }
    }
    $problems = @($conflicts) + @($missing)
    if ($problems.Count -gt 0) { throw "Req safeguard stopped the sync before writing either output.`n$($problems -join "`n")" }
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
        $status = if ($story.state -eq 'closed') { 'DONE' } elseif ($labels -contains 'needs:figma-link' -and $labels -notcontains 'design:approved') { 'NEEDS FIGMA' } elseif (!$deps) { 'BLOCKED (missing Depends on)' } elseif ($blocked.Count) { 'BLOCKED (' + (($blocked | ForEach-Object { "#$_" }) -join ', ') + ')' } else { 'READY' }
        [pscustomobject]@{ Issue=$story; Sprint=(Sprint $story); Status=$status; Model=(Meta $story); Requirements=(Field $story.body 'Requirements'); RequirementCell=''; Owned=(Field $story.body 'Owned Paths'); Conflict=(Field $story.body 'Do NOT Run Concurrently With'); Grep=(Field $story.body 'Grep Command') }
    }
    $queuePath = Join-Path (Get-Location) 'AGENT_QUEUE.md'
    Confirm-QueueRequirements $rows (Get-QueueRequirements $queuePath) $UpdateRequirementsFor
    $sprintNames = @(@($milestones | ForEach-Object title) + @($rows | ForEach-Object Sprint) + @($epics | ForEach-Object { Sprint $_ }) | Sort-Object -Unique)
    $open = @($rows | Where-Object { $_.Issue.state -eq 'open' } | Sort-Object Sprint, @{Expression={$_.Issue.number}})
    $ready = @($open | Where-Object Status -eq 'READY')
    $closed = @($rows | Where-Object { $_.Issue.state -eq 'closed' })
    $active = @($sprintNames | Where-Object { $name = $_; @($milestones | Where-Object { $_.title -eq $name -and $_.state -eq 'open' }).Count } | Select-Object -First 1)
    $activeName = if ($active.Count) { $active[0] } else { 'None' }
    $q = New-Object System.Collections.Generic.List[string]
    $q.Add('# Agent Queue')
    $q.Add("Updated UTC: $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ss')) | Active: $(Cell $activeName) | Ready: $($ready.Count) | Figma Gate: $(@($open | Where-Object Status -eq 'NEEDS FIGMA').Count) | Blocked: $(@($open | Where-Object { $_.Status -like 'BLOCKED*' }).Count) | Done: $($closed.Count)/$($stories.Count)")
    foreach ($sprint in $sprintNames) {
        $sprintStories = @($rows | Where-Object Sprint -eq $sprint | Sort-Object { $_.Issue.number })
        $done = @($sprintStories | Where-Object { $_.Issue.state -eq 'closed' }).Count
        $sprintEpics = @($epics | Where-Object { (Sprint $_) -eq $sprint })
        $epicLinks = if ($sprintEpics.Count) { (@($sprintEpics | ForEach-Object { (IssueLink $_) }) -join ', ') } else { 'None' }
        $q.Add(''); $q.Add("## $(Cell $sprint) — Epic $epicLinks ($done/$($sprintStories.Count) Done)"); $q.Add('')
        $q.Add('| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |'); $q.Add('| --- | --- | --- | --- | --- | --- | --- |')
        foreach ($r in $sprintStories) {
            $q.Add("| $(IssueLink $r.Issue) | $(Cell $r.Issue.title) | $(Cell $r.Status) | $(Cell $r.Model) | $($r.RequirementCell) | $(Cell (LockText $r.Conflict)) | $(ShortPaths $r.Owned) |")
        }
    }
    $q.Add(''); $q.Add('Gate 1 (Story): `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1` | Gate 2 (Sprint): `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1`')
    $q.Add('Playbook Prompts: See AGENT_PLAYBOOK.md')
    $percent = if ($stories.Count) { [math]::Round(100 * $closed.Count / $stories.Count) } else { 0 }
    $filled = [int][math]::Floor($percent / 10)
    $m = New-Object System.Collections.Generic.List[string]
    $m.Add('# Reviteer MASTER'); $m.Add(''); $m.Add("Progress: [$('█' * $filled)$('░' * (10 - $filled))] $percent% ($($closed.Count)/$($stories.Count) stories)"); $m.Add(''); $m.Add('| Sprint Milestone | Epic Issue | Stories Done / Total | Gate 2 Status | State |'); $m.Add('| --- | --- | --- | --- | --- |')
    $sprintNames = @(@($milestones | ForEach-Object title) + @($rows | ForEach-Object Sprint) + @($epics | ForEach-Object { Sprint $_ }) | Sort-Object -Unique)
    foreach ($sprint in $sprintNames) {
        $sprintStories = @($rows | Where-Object Sprint -eq $sprint); $done = @($sprintStories | Where-Object { $_.Issue.state -ieq 'closed' }).Count; $total = $sprintStories.Count
        $allStoriesClosed = ($total -gt 0) -and ($done -eq $total)
        $sprintMilestone = @($milestones | Where-Object { $_.title -eq $sprint } | Select-Object -First 1)
        $milestoneOpen = ($sprintMilestone.Count -gt 0) -and (([string]$sprintMilestone[0].state) -ieq 'open')
        $sprintEpics = @($epics | Where-Object { (Sprint $_) -eq $sprint })
        if (!$sprintEpics.Count) { $m.Add("| $(Cell $sprint) | None | $done / $total | Pending | No epic |") }
        foreach ($epic in $sprintEpics) {
            $epicClosed = ([string]$epic.state) -ieq 'closed'
            $gate = if ($epicClosed -and $allStoriesClosed) {
                if ($milestoneOpen) { 'PASS (Milestone Open)' } else { 'PASS' }
            } elseif (-not $epicClosed -and $allStoriesClosed) {
                'Ready for Gate 2'
            } else {
                'Pending'
            }
            $m.Add("| $(Cell $sprint) | $(IssueLink $epic) | $done / $total | $(Cell $gate) | $($epic.state) |")
        }
    }
    $m.Add(''); $m.Add('## Last 5 completed stories')
    foreach ($r in @($closed | Sort-Object { $_.Issue.closed_at } -Descending | Select-Object -First 5)) { $m.Add("- $(IssueLink $r.Issue) $(Cell $r.Issue.title) — $($r.Model); Requirements: $($r.Requirements); Parallel conflict: $($r.Conflict)") }
    $m.Add(''); $m.Add('## Next 5 queued stories')
    foreach ($r in @($open | Select-Object -First 5)) { $m.Add("- $(IssueLink $r.Issue) $(Cell $r.Issue.title) — $($r.Status); $($r.Model); Requirements: $($r.Requirements); Parallel conflict: $($r.Conflict)") }
    if ($DryRun) { Write-Host "Dry run for ${repo}: no files or issues changed."; Write-Host ($q -join "`n"); Write-Host ($m -join "`n"); exit 0 }
    # Update the remote first; never overwrite the local queue on a failed remote update.
    $temp = [IO.Path]::GetTempFileName()
    try { [IO.File]::WriteAllText($temp, ($m -join "`n"), (New-Object System.Text.UTF8Encoding($false))); & gh issue edit $masters[0].number --repo $repo --body-file $temp; if ($LASTEXITCODE -ne 0) { throw 'MASTER issue update failed.' } } finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    [IO.File]::WriteAllText($queuePath, ($q -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Updated MASTER #$($masters[0].number) and AGENT_QUEUE.md for $repo."
    exit 0
} catch { Write-Host "GitHub sync failed: $_" -ForegroundColor Red; exit 1 }

