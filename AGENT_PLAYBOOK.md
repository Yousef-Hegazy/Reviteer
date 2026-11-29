# Agent Playbook

## Global Question & Clarification Protocol (Applies to All Templates)

- Never halt mid-investigation to ask a single isolated question.
- Finish your initial investigation first (`gh issue view`, surgical `rg -n`, and inspecting relevant paths and prerequisites). Resolve routine architecture, contract, file-path, package, and scope decisions autonomously.
- Pause only for genuine external blockers, such as an unprovided Figma link or external credentials. Batch blockers into one numbered list with context and a **Recommended Answer (Default)** when applicable.

## Autonomous Execution (Fire-and-Forget)

- `Owned Paths` guides where a feature primarily lives; it is not a hard lock. Agents are pre-approved to create or modify files anywhere in the repo, including `src/Reviteer.Contracts/`, host/UI shell wiring, and tests, and to install needed MIT, Apache-2.0, BSD-3, or Boost licensed NuGet/npm packages to finish a story cleanly. Run `dotnet run --project tools/Reviteer.ContractGen` after contract changes; never hand-edit `generated.ts`.
- Keep the hard guardrails: non-blocking async UI (NFR-01), security (SEC-01–SEC-05), permissive licenses (never GPL/LGPL or bundle ODA), Gate 1 (`scripts/hygiene-changed.ps1`), and isolated Git worktrees for parallel agents.

## Prompt Template A — Implement a User Story

```text
Implement issue #<NUM>.
Figma link: <URL> (optional — include ONLY if registering a brand-new Figma Dev MCP link)

Read AGENTS.md rules first (autonomous execution, VSA, idiomatic GoF, TanStack Query + Zustand, no custom createContext, shadcn/ui primitives, no URL router).
Follow the Global Question Protocol above: batch all genuine questions once after full investigation with a Recommended Answer for each.
Run `gh issue view` for this issue; read Requirements, Owned Paths, Parallel Lock, and Acceptance Criteria. Check AGENT_QUEUE.md for concurrent conflicts.
Run ONLY this issue's surgical `rg -n` Grep Command against docs/ and inspect narrow matched ranges (-C 5); never read full spec files.
If `area:ui`: if a Figma link was supplied above, record it in DESIGN.md and swap `needs:figma-link` -> `design:approved` via `gh issue edit`; otherwise look up this issue's link in DESIGN.md. Inspect it via the local Figma Dev MCP Server before coding. STOP only if no link exists in either the prompt or DESIGN.md.
Create a new branch `story/<issue-num>-<short-auto-slug>` (pick a concise 2-3 word slug yourself). When running in parallel with another agent, NEVER run `git checkout -b` inside the shared primary checkout (`D:\personal_projects\.Net\Reviteer`); instead run `git fetch origin && git worktree add ../Reviteer-s<issue-num> -b story/<issue-num>-<slug> origin/main` and perform all edits, builds, and tests inside that sibling worktree.
Use Owned Paths as a guide and make all repo-wide changes and permissively licensed package additions needed to complete the story. If Reviteer.Contracts changes, run `dotnet run --project tools/Reviteer.ContractGen`; never hand-edit generated.ts.
Run targeted tests and Gate 1 (`powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`) until 100% green.
Commit, rebase onto `origin/main` if needed, merge cleanly into `main`, push `origin/main`, remove any sibling worktree (`git worktree remove ../Reviteer-s<issue-num>`), close this issue via `gh issue close` with a concise Gate 1 summary, run `powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1`, and commit/push the updated AGENT_QUEUE.md.
```

## Quick Dual-Agent Parallel Execution Checklist

- Pick READY rows from the active Sprint table in AGENT_QUEUE.md and coordinate overlapping work to avoid conflicts; Owned Paths is a guide, not a lock.
- NEVER run `git checkout -b` inside the shared primary checkout (`D:\personal_projects\.Net\Reviteer`) when running in parallel. Each agent MUST start by creating its own isolated sibling worktree from `origin/main`: `git fetch origin && git worktree add ../Reviteer-s<issue-num> -b story/<issue-num>-<slug> origin/main`.
- Do ALL edits, builds, and tests exclusively inside each agent's own sibling worktree (`../Reviteer-s<issue-num>`).
- Merge Agent A into `main` first, run Gate 1, push `origin/main`, and remove Agent A's worktree (`git worktree remove ../Reviteer-s<A-num>`).
- Rebase Agent B onto `origin/main`, run Gate 1 inside Agent B's worktree, merge cleanly into `main`, push `origin/main`, and remove Agent B's worktree (`git worktree remove ../Reviteer-s<B-num>`).
- Run `scripts/sync-github-state.ps1` and commit/push `AGENT_QUEUE.md`.

## Prompt Template B — Sprint Verification & Epic Closeout (Gate 2)

```text
Verify and close Sprint <N>.

Look up the Sprint <N> Milestone title and Epic issue number automatically from AGENT_QUEUE.md (or `gh issue list --label type:epic`).
Run `gh issue list --milestone "<MILESTONE_TITLE>" --label type:story --state open` and STOP if any `type:story` issues remain open.
Run `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1`. If Gate 2 fails, fix ONLY the failing hygiene, build, or test issue and rerun until 100% green.
Close the Epic with a formatted Gate 2 Sign-Off Summary comment (sprint, verification command, hygiene/build/test results, and evidence), and close the Milestone via `gh api`.
Run `powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1` and commit/push the updated AGENT_QUEUE.md.
```

## Prompt Template C — Stitch MCP UI Design Request

```text
Design issue #<NUM> in Stitch MCP.

Run `gh issue view` for this issue to pull the screen/slice name, Requirements, and surgical `rg -n` Grep Command; run ONLY that `rg -n` command against docs/ for exact FR/NFR UX requirements.
Inspect the "Shared Design System & Tokens" section in DESIGN.md first so every screen inherits the locked palette, typography, and shell chrome.
Inspect `src/Reviteer.Desktop.UI/src/shared/theme/tokens.css` for Light/Dark semantic tokens and list the shadcn/ui primitives in `src/Reviteer.Desktop.UI/src/shared/ui/`.
Design for non-technical architects: clean zero-touch happy path, calm visual hierarchy, and clear Green/Amber/Red traffic-light states. Provide Light and Dark variants mapped to semantic tokens, plus English LTR and Arabic RTL layouts using logical spacing without clipped Arabic strings.
Compose strictly from Day-1 shadcn/ui primitives (Sheet, Dialog, Tabs, Card, Badge, Table, Button, Select, Slider, Progress, Alert, Tooltip) and the unified R3F viewport shell—no URL router chrome or breadcrumbs.
Deliver a Stitch preview for developer review, Figma export, and recording in DESIGN.md (swapping `needs:figma-link` -> `design:approved`).
```
