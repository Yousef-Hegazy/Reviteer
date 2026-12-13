# CLAUDE.md

All project rules live in `AGENTS.md` (single source of truth). Do not copy them here; edit `AGENTS.md` instead.

@AGENTS.md

## Claude Code specifics

- Search with `rg -n` and read narrow ranges with `sed -n 'A,Bp'` (or Read with `offset`/`limit`). Never dump whole files.
- Git Bash does not have `rtk` on PATH; use it from PowerShell where installed, otherwise plain `dotnet`/`pnpm`/`git`.
- AI response failures: follow `docs/ai-response-diagnostics.md` (traces in `%LOCALAPPDATA%\Reviteer\Diagnostics\ai-responses\`). Parse with `python -X utf8` (traces contain Arabic text).
- Simplified (guided) mode contract: ask the user questions in the chat, then build, without switching to Advanced mode. A failure that sends the user to Advanced or out of the chat is a bug.
