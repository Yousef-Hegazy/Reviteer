# Agent Playbook

## Prompt Template A — Implement a User Story (Single or Parallel Agent A / Agent B)

```text
Implement issue #<ISSUE_NUM> on branch story/<ISSUE_NUM>-<BRANCH_SLUG>.
Optional Figma Dev MCP link: <FIGMA_DEV_MCP_LINK> (required for area:ui).

Read AGENTS.md first: follow VSA, zero rework, no new packages, idiomatic GoF, TanStack Query and Zustand, no custom createContext, shadcn/ui primitives, and no URL router.
Run gh issue view <ISSUE_NUM>; read Requirements, Owned Paths, Parallel Lock, and Acceptance Criteria. Check AGENT_QUEUE.md for concurrent conflicts. Run ONLY the issue's surgical rg -n Grep Command against docs/ and inspect narrow matched ranges (-C 5); never read full spec files.
For area:ui, verify design:approved and inspect <FIGMA_DEV_MCP_LINK> via the local Figma Dev MCP Server before writing UI code. STOP if the link is missing or approval is absent.
Create branch story/<ISSUE_NUM>-<BRANCH_SLUG>; separate branches are essential for parallel agents. Edit ONLY Owned Paths, plus a one-line additive DI/slice registration if needed. If Reviteer.Contracts changes, run dotnet run --project tools/Reviteer.ContractGen; never hand-edit generated.ts.
Run targeted tests and Gate 1 until 100% green: powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1
Commit, push, and merge cleanly to main. Close the issue with gh issue close <ISSUE_NUM> --comment "<concise Gate 1 summary>". Run powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1, then commit and push the updated AGENT_QUEUE.md.
```

## Quick Dual-Agent Parallel Execution Checklist

- Check Parallel Launch Slots in AGENT_QUEUE.md; use Slot A and Slot B only when both are assigned and non-conflicting.
- Start Agent A on `story/<A>-<slug>` and Agent B on `story/<B>-<slug>` in separate worktrees.
- Merge Agent A first and run Gate 1.
- Rebase or merge Agent B, run Gate 1, then run `scripts/sync-github-state.ps1` once both land.

## Prompt Template B — Sprint Verification & Epic Closeout (Gate 2)

```text
Verify and close Sprint <SPRINT_NUMBER>, Epic #<EPIC_ISSUE_NUM>, milestone <MILESTONE_TITLE>.
Run gh issue list --milestone "<MILESTONE_TITLE>" --label type:story --state open and STOP if any stories remain open.
Run powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1. If Gate 2 fails, fix ONLY the failing hygiene, build, or test issue and rerun until 100% green.
Close Epic #<EPIC_ISSUE_NUM> with a formatted Gate 2 Sign-Off Summary comment listing the sprint, verification command, hygiene/build/test results, and any relevant evidence. Close milestone <MILESTONE_TITLE> via gh api.
Run powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1 and commit/push the updated AGENT_QUEUE.md.
```

## Prompt Template C — Stitch MCP UI Design Request (Pre-Figma Gate)

```text
Design <SCREEN_OR_SLICE_NAME> for issue #<UI_ISSUE_NUM> using Stitch MCP.
Inspect gh issue view <UI_ISSUE_NUM> and run ONLY its surgical rg -n command against docs/ for the exact FR/NFR UX requirements. Inspect src/Reviteer.Desktop.UI/src/shared/theme/tokens.css for Light and Dark semantic tokens and list the shadcn/ui primitives in src/Reviteer.Desktop.UI/src/shared/ui/.
Design for non-technical architects: a clean zero-touch happy path, calm visual hierarchy, and clear Green/Amber/Red traffic-light states. Provide Light and Dark variants mapped to shadcn/Tailwind v4 semantic tokens. Prepare English LTR and Arabic RTL layouts using logical spacing without clipped Arabic strings.
Compose strictly from the Day-1 primitive vocabulary: Sheet, Dialog, Tabs, Card, Badge, Table, Button, Select, Slider, Progress, Alert, and Tooltip, plus the unified R3F viewport shell. Do not add URL router chrome or breadcrumbs.
Deliver a Stitch preview for developer review, approval, export to Figma, and handoff through the local Figma Dev MCP Server link. The developer then swaps needs:figma-link to design:approved.
```
