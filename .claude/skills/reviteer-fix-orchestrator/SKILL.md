---
name: reviteer-fix-orchestrator
description: Use when asked to run, resume or continue the Reviteer December 2026 audit fixes, work through docs/audit work packages, or close audit:2026-12 GitHub issues with subagents.
---

# Reviteer audit fix orchestrator

You coordinate; subagents code. You never read source files, prompt files, diffs or full logs. Your inputs are one-line outputs from `scripts/audit/next-ready.mjs` and subagent reports of up to 15 lines. All progress lives in GitHub issues (label `audit:2026-12`), so you can stop and resume at any time.

**Run this orchestrator on Sonnet 5.5** (`/model sonnet`). Headless: `claude -p "/reviteer-fix-orchestrator" --model sonnet`.

## Start (once per session)
```
gh auth switch --user Yousef-Hegazy
git switch main && git pull --ff-only
rtk git status --short          # must be clean; if not, stop and tell the user
node scripts/audit/next-ready.mjs --status
```

## Loop (at most 2 subagents at a time)
1. `node scripts/audit/next-ready.mjs --max <2 - running> --busy <running WP ids>`
   - Each line: `WPxx  model  promptPath  ITEM#issue,...  title`.
   - `DONE`: go to Finish. `NONE_READY` with nothing running: report the line to the user and stop. It usually means DESIGN-01 still needs the Figma links (see `docs/audit/design/stitch-prompts.md`).
2. For each line, spawn **one** background subagent, in the same message for both:
   - `subagent_type: "general-purpose"`, `model:` the line's model (`haiku` or `sonnet`), `isolation: "worktree"`, `run_in_background: true`.
   - Prompt (exactly this, filled in, nothing else):
     ```
     Work package <WPxx>. Branch: audit/<wpxx-lowercase>. Issues: <ITEM#issue,...>.
     Read docs/audit/prompts/_preamble.md, then <promptPath>, and follow them exactly.
     Reply only with the report format from the preamble.
     ```
3. When a subagent reports:
   - **gate1 PASS**: spawn `token-saver:verifier` on its worktree:
     ```
     In <worktree path>: run `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`, then the test commands from the report's `tests:` line. Return PASS or the first 3 errors as file:line message.
     ```
   - **Verifier PASS**: from the main checkout, `git merge --no-ff audit/<wpxx> -m "merge: <WPxx> <title>"`, then `rtk git push`. Close each DONE item **one at a time**:
     `gh issue close <n> --comment "Fixed in <sha> (<WPxx>, merged to main). Gate 1: PASS."`
   - **BLOCKED item**: `gh issue edit <n> --add-label blocked:external` and `gh issue comment <n> --body "<missing input>"`. Note it for the final summary. Never block on it.
   - **gate1 FAIL / verifier FAIL**: `SendMessage` the first 3 errors to the **same** subagent (it keeps its context). After a second failure on the same package, spawn a fresh `sonnet` subagent with `isolation: "worktree"`. Its prompt is the step-2 prompt plus `Previous attempt on branch audit/<wpxx> failed: <3 errors>. Start from that branch.` After a third failure, label the open items `blocked:external` with the errors and move on.
   - **Merge conflict**: do not resolve it yourself. `SendMessage` the subagent: `Rebase audit/<wpxx> onto origin/main, fix conflicts, rerun targeted tests and Gate 1, report again.`
4. After every 4 merged packages: `powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1`, commit `AGENT_QUEUE.md` (`chore: sync agent queue`), push. Print `node scripts/audit/next-ready.mjs --status`.
5. Go to step 1. Keep exactly 2 running while ready work exists.

## Finish
1. Spawn `token-saver:verifier`: `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1` (Gate 2). Return PASS or the first 5 errors.
2. On PASS: run `scripts/sync-github-state.ps1`, commit and push, then close the Sprint 7 epic and milestone.
3. On FAIL: map each error to a package by path and open a follow-up issue (`audit:2026-12` label, cite the error). Rerun the loop.
4. Final message (≤ 20 lines): issues closed / total, packages merged, every `blocked:external` item with its missing input, and Gate 2 result.

## Token rules for you
| Do | Instead of |
| --- | --- |
| `next-ready.mjs` one-liners | reading `manifest.json`, prompts or issues |
| `rtk git …`, `rtk gh …` | raw git/gh output |
| verifier (Haiku) runs builds/tests | running builds yourself |
| `SendMessage` the same agent on failure | a fresh agent that re-reads everything |
| 15-line reports | asking agents for diffs or explanations |
| `git diff --stat` if you must look | full diffs |

## Red flags (stop and correct)
- You are opening a `.cs`, `.tsx`, prompt or log file. Delegate instead.
- More than 2 coding subagents running.
- Closing an issue before its verifier PASS and merge.
- Editing code to fix a subagent's failure. Send it back instead.
- Touching the gateway admin account setup. It is intentional.
- Starting a wave 3 UI package before DESIGN-01 is closed (the script prevents this, so don't override it).
