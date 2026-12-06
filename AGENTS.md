# Product Priority & Zero-Rework Day-1 Foundation Laws

Priority: 1. UX (zero lag, intuitive) -> 2. UI (clean bilingual EN/AR, Light/Dark) -> 3. Solution Completeness.

- **Autonomous Execution (Fire-and-Forget):** `Owned Paths` guides where a feature primarily lives; it is not a hard lock. Agents are pre-approved to create or modify files anywhere in the repo, including `src/Reviteer.Contracts/`, host/UI shell wiring, and tests, and to install needed NuGet/npm packages with MIT, Apache-2.0, BSD-3, or Boost licenses to finish a story cleanly. After changing contracts, run `dotnet run --project tools/Reviteer.ContractGen`.
- **Keep Only Hard Guardrails:** Enforce non-blocking async UI (NFR-01), security (SEC-01–SEC-05), permissive licensing (never GPL/LGPL or bundle ODA), Gate 1 (`scripts/hygiene-changed.ps1`), and isolated Git worktrees for parallel agents.
- **Pause Only for True External Blockers:** Ask the developer only when genuinely external assets or inputs are missing, such as an unprovided Figma link or external credentials; never pause for routine architecture, contract, file-path, or package decisions.
- Zero UI-Thread Locking (NFR-01): Never run synchronous I/O, CAD parsing, geometry math, OCR, or heavy buffer builds on the Photino UI loop or React main thread. Use async/await, `Channel<T>`, `CancellationToken`, and Web Workers with transferable `Float32Array` buffers.
- Security (SEC-01–SEC-05): Never embed secrets or API keys. Restrict Windows Named Pipe ACLs to the current user SID; enforce strict WebView2 CSP; canonicalize and allowlist paths crossing JS/C#; use Windows DPAPI for local tokens. Configure `ProcessStartInfo` with `UseShellExecute = false`, `ArgumentList`, and hard timeouts.
- Licensing Hygiene: Only MIT, Apache-2.0, BSD-3 and Boost licenses. Never bundle ODA File Converter or link GPL/LGPL binaries.

# Strict Token Discipline — Surgical Grep-Only Rule (NFR-10)

Never read full files in `docs/`, full JSON fixtures, or full `generated.ts`. The documentation files are:

- `01_-_Reviteer_Product_&_System_Requirements_(FRD_+_NFRD).md`
- `02_-_Reviteer_Data_Architecture,_Compliance_&_AI_Sprint_Blueprint.md`

Every GitHub story and `AGENT_QUEUE.md` entry lists exact `Requirements:` (FR-xx, NFR-xx, SEC-xx) and a surgical `Grep Command:` (`rg -n "..." docs/`). Run only the story's `rg -n` command (or symbol search in `src/`) and read only narrow matched ranges (`-C 5` or targeted line slices).

- Token tools on this machine: prefix noisy commands with `rtk` (`rtk dotnet build`, `rtk dotnet test`, `rtk pnpm …`, `rtk git …`, `rtk gh …`, `rtk err <cmd>`); search with `rg -n` or `ast-grep`. Audit fixes run through `/reviteer-fix-orchestrator` (`docs/audit/`).
- For AI review failures such as `Provider returned invalid conversion questions`, start with [AI response diagnostics](docs/ai-response-diagnostics.md#inspect-a-failed-review). Match the real local response by `jobId` and `attemptId` before changing the parser. Read only the relevant trace entries.

# Vertical Slice Architecture (VSA) & Parallel 2-Agent Safety

- Backend slices are self-contained in `Features/<SliceName>/`, owning request/response, handler, validator, tests, and `Add<SliceName>()` DI registration.
- Frontend slices live in `src/Reviteer.Desktop.UI/src/features/<slice-name>/`, owning `api/` TanStack Query hooks, an isolated `store/` Zustand store, `components/`, `workers/`, and tests.
- Use `Owned Paths` as a guide, coordinate overlapping work, and use isolated Git worktrees when agents run in parallel; repo-wide changes needed to complete the story are pre-approved.
- Contract-First: Change DTOs only in `src/Reviteer.Contracts/`, then run `dotnet run --project tools/Reviteer.ContractGen`. Never hand-edit `generated.ts`.

# Frontend State, Caching, `shadcn/ui` Accessibility, Theming & Stitch -> Figma Design Gate

- Route all asynchronous host/Photino IPC queries and mutations through TanStack Query hooks; no manual `useEffect` fetch-and-`setState`.
- **Path Aliases:** Use `@/*` for cross-folder imports in `src/Reviteer.Desktop.UI/src/` (no `../` imports; same-folder `./` is fine).
- No Frontend URL Router: Do NOT install `react-router` or `@tanstack/react-router`. Navigation uses `useShellStore.activeView` (`'workspace' | 'standards' | 'reports' | 'settings'`) plus `shadcn/ui` `Sheet`/`Dialog`/`Tabs` so the R3F WebGL `<Canvas>` stays mounted without losing GPU buffers and Photino local-origin routing never breaks.
- Put shared UI/feature client state in granular Zustand stores with selector subscriptions (`useStore((s) => s.field)`).
- Ban custom `createContext` / `useContext` in `src/features/**`, `src/shared/stores/**`, and `src/shared/bridge/**`. Only library root providers in `App.tsx`/`main.tsx` (`QueryClientProvider`, `DirectionProvider`, `TooltipProvider`) and generated primitives strictly in `src/shared/ui/**` are permitted.
- Compose all interactive controls (buttons, dialogs, drawers/sheets, selects, dropdowns, tabs, tooltips, inputs, sliders, tables, alerts, toasts) from `@/shared/ui/*`. Never hand-roll inaccessible interactive divs, modals, selects or tabs. Keep primitives free of domain logic.
- Use semantic shadcn and Reviteer tokens from `src/shared/theme/tokens.css` (e.g. `bg-background`, `bg-card`, `text-foreground`, `border-border`, `dark:*`) and Tailwind logical properties (`ms-`, `me-`, `ps-`, `pe-`, `text-start`) for LTR/RTL. Never hardcode raw hex colors in components.
- All UI stories MUST inherit the locked global palette, typography, and spacing tokens recorded under "Shared Design System & Tokens" in `DESIGN.md` and wired in `src/shared/theme/tokens.css`.
- Mandatory design pipeline for every `area:ui` story: (1) design via Stitch MCP; (2) developer reviews, approves and exports to Figma; (3) developer supplies the local Figma Dev MCP Server link and moves `needs:figma-link` to `design:approved`; (4) agent inspects the approved node using the local Figma Dev MCP Server and implements it faithfully with primitives and tokens. Never invent layouts or freestyle styling. If `needs:figma-link` remains and no link is supplied, stop and ask for it before coding.
- Every approved Figma Dev MCP link is stored in root `DESIGN.md`. Whenever the developer gives a Figma link to any agent, that agent MUST record/update it in `DESIGN.md` and swap `needs:figma-link` -> `design:approved` on the matching GitHub issue.

# Clean Code & Idiomatic GoF Design Patterns (C#/.NET 10 & React/TS)

Use modular SOLID code, a soft ~350-line file cap, composition over inheritance, and at most two inheritance levels. Avoid rigid Java-style boilerplate and empty marker interfaces.

- Strategy: DI interfaces / TS record maps, e.g. `ICadIngestionProvider`, `IStandardsParser`, `IAiEnricher`, rule mappers.
- Chain of Responsibility: async CAD ingestion fallback, 3-Tier Height Cascade, PDF/OCR waterfall.
- Adapter: Revit 2025/2026/2027 shims, `ACadSharp` to `RawCadGraph`, `photinoBridge.ts`.
- Facade: boundary orchestrators such as `ConversionPipelineFacade`, `RevitBridgeClient`, React slice action hooks.
- Builder / Immutable Records: validated `SemanticBuildingModel` with C# `record`/`init` and deterministic ordering.
- Command: multi-pass Revit `ExternalEvent` transaction commands such as `CreateLevelsCommand` and `CreateWallsCommand`.
- Observer / Pub-Sub: .NET channels and `IProgress<ProgressUpdate>`; granular Zustand selectors and TanStack Query invalidation.

# Story Workflow & Dual Verification Gates

- **GitHub Account:** Always use `Yousef-Hegazy` for `gh` CLI and `sync-github-state.ps1` operations in this repo (`gh auth switch --user Yousef-Hegazy` before creating, editing, closing, or syncing issues).
- Start: Check `AGENT_QUEUE.md`, verify no active concurrent conflict, check the Figma Dev MCP link for `area:ui`, inspect `gh issue view <num>`, grep only listed FR/NFR/SEC lines, and work on `story/<num>-<slug>` (or a clean commit on `main` when solo).
- **Batched Questions Only:** Complete the initial investigation and batch genuine external blockers into one numbered list, with a clearly marked **Recommended Answer (Default)** when applicable.
- Gate 1: Before closing every story run `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`; changed-file hygiene and targeted tests must pass 100%.
- Close: Commit and push; close the GitHub issue with the Gate 1 summary; immediately run `powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1` to regenerate `AGENT_QUEUE.md` and update pinned MASTER #1; commit the updated queue.
- Gate 2: When all stories in a Sprint Epic are closed, run `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1` for a full clean build, hygiene scan, xunit.v3 and Vitest suites. Close the Sprint Epic and Milestone only after it passes, then run `scripts/sync-github-state.ps1`.
