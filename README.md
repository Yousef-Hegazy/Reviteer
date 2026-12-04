# Reviteer

Reviteer is a local-first desktop engineering and BIM/CAD interoperability platform built on a **Vertical Slice Architecture (VSA)** and a **Day-1 Complete Foundation**.

## Release 1.0 Architecture

- **`src/Reviteer.Contracts`**: Immutable DTOs and `System.Text.Json` compile-time source generation (`ReviteerJsonContext`).
- **`src/Reviteer.Ingestion`**: CAD/DWG/DXF ingestion (`ACadSharp`).
- **`src/Reviteer.GeometryEngine`**: Spatial topology and boolean geometry (`NetTopologySuite`, `Clipper2`).
- **`src/Reviteer.Standards`**: Digital PDF standards parsing and local ONNX OCR (`PdfPig`, `RapidOcrNet`).
- **`src/Reviteer.Enrichment`**: Domain enrichment and standards mapping.
- **`src/Reviteer.Desktop`**: `Photino.NET` desktop host (`net10.0-windows`) with `Channel<T>` IPC dispatcher, `Microsoft.Extensions.DependencyInjection`, and Windows DPAPI (`ProtectedData`).
- **`src/Reviteer.Desktop.UI`**: React 19 + TypeScript + Vite 8 + Tailwind CSS v4 frontend compiled into `src/Reviteer.Desktop/wwwroot`.
- **`src/Reviteer.RevitBridge`**: Multi-targeted (`net8.0-windows;net10.0-windows`) Autodesk Revit bridge with conditional `RevitAPI.dll` / `RevitAPIUI.dll` resolution via `$(Revit2027Dir)`.
- **`tools/Reviteer.ContractGen`**: Deterministic C# → TypeScript contract generator outputting `src/Reviteer.Desktop.UI/src/shared/contracts/generated.ts`.

## Day-1 Technology Stack

- **Backend (.NET 10, Central Package Management)**: `Photino.NET` 4.0.16, `ACadSharp` 3.8.35, `NetTopologySuite` 2.6.0, `Clipper2` 2.0.0, `PdfPig` 0.1.14, `RapidOcrNet` 4.2.0, `Microsoft.Extensions.*` 10.0.10, `System.Security.Cryptography.ProtectedData` 10.0.10, `xunit.v3` 4.0.3.
- **Frontend**: React 19, TypeScript (strict), Vite 8, Tailwind CSS v4 (Light/Dark `@custom-variant dark` + semantic `@theme` tokens), TanStack Query v5, Zustand v5 (zero custom React Context for app/feature state), `i18next` + `react-i18next` (EN LTR + AR RTL), Three.js + `@react-three/fiber` 9.x + `@react-three/drei`, Vitest, ESLint flat config.

## Design & UI Workflow (Stitch → Figma Dev MCP → Tailwind v4)

Semantic design tokens live in `src/Reviteer.Desktop.UI/src/shared/theme/tokens.css` using Tailwind v4 `@theme` and `@custom-variant dark`. Tokens exported from Stitch or Figma Dev MCP map directly to these semantic CSS variables (`--color-surface`, `--color-surface-elevated`, `--color-border`, `--color-ink`, `--color-ink-muted`, `--color-accent`, `--color-status-*`) without refactoring feature components.

## Specifications & Planning Docs

Existing specifications in `docs/`:
- `docs/01_-_Reviteer_Product_&_System_Requirements_(FRD_+_NFRD).md`
- `docs/02_-_Reviteer_Data_Architecture,_Compliance_&_AI_Sprint_Blueprint.md`

See also: [AGENTS.md](AGENTS.md) and [AGENT_QUEUE.md](AGENT_QUEUE.md) (when present).

## Local Development Commands

### Full-Stack Live HMR (Photino + Vite)
- **JetBrains Rider (1-Click Run / Debug):** Select `Reviteer Full Stack (HMR)` in the top toolbar and click Run or Debug.
- **Terminal (1-Command):** `powershell -ExecutionPolicy Bypass -File scripts/dev.ps1`

### Generate TypeScript Contracts
```powershell
dotnet run --project tools\Reviteer.ContractGen
```

### Frontend Build, Lint, Typecheck & Test
```powershell
cd src\Reviteer.Desktop.UI
npm ci
npm run build
npx eslint .
npx tsc --noEmit
npm test -- --run
```

### Solution Restore, Build & Test
```powershell
dotnet restore
dotnet build Reviteer.sln
dotnet test Reviteer.sln
```

## Engineering Acceptance Matrix (#42)

### Run the real-project golden regression

Use Windows with the .NET 10 SDK and Node.js 26. Set the path to the approved local copy of the original drawing, retaining the filename `Drawing-.dwg`.

```powershell
$env:REVITEER_KSA_PROJECT_DWG = 'C:\fixtures\Drawing-.dwg'
dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --filter 'FullyQualifiedName~RealKsaProject'
```

The test runs the production conversion twice with the same reviewed wall and column mappings, captures the model at the Revit bridge boundary, and runs the production QA JSON export worker. An in-process bridge response makes the check independent of a running Revit session. The golden file contains SHA-256 digests for the drawing, model JSON, and QA JSON in that order. Keep the drawing and generated model and report files in approved local storage. Review any change to the output before updating the digests. CI runs the synthetic fixtures and skips this private-input check when the variable is unset.

### KSA Beta Packaging Checklist

- [ ] Restore the solution, build the production frontend, and run both verification gates with the approved KSA drawing configured.

  ```powershell
  dotnet restore Reviteer.sln
  dotnet build Reviteer.sln -c Release
  powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1
  powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1
  ```

- [ ] Build the per-user installer from PowerShell. Populate `$revitApiDirectories` with verified API directories for `2025/net8.0-windows`, `2025/net10.0-windows`, `2026/net8.0-windows`, `2026/net10.0-windows`, and `2027/net10.0-windows`. Set `$innoCompiler` to the installed Inno Setup compiler path.

  ```powershell
  & .\installer\Build-Installer.ps1 -RevitApiDirectories $revitApiDirectories -Version 1.0.0 -Compiler $innoCompiler
  ```

- [ ] Confirm the installer is under 120 MB and installs and uninstalls on a clean Windows user account without elevation. Verify the detected Revit runtime matches the per-user add-in and that the desktop opens with its shipped profile and starter template.
- [ ] Smoke test the installed build in English and Arabic with Revit closed and with a supported Revit session running. Verify CAD preview, QA JSON export, Revit build and reopen, and watchdog recovery. Record the installer size, idle memory, viewport responsiveness, and villa build time against the release requirements.
- [ ] Record the installer checksum and verification results before distribution.

### Measured Fixture & Packaged-UI Results

| Target | Mode | Host Serialize / Core Latency | Worker Ready | Entities / Blocks / Layers | Key Verified Assertions & Omissions |
| --- | --- | --- | --- | --- | --- |
| Local `Drawing-.dwg` (not committed) | Live Revit 2027 (`smoke-desktop-driver.mjs`) | 74.73 ms | 17.8 ms | 759 / 6 / 106 | 2/4 regions included (384/758 elements), 2 regions excluded (`Regions 1, 4`), Levels 3/3 (35 ms), Walls 129/129 (658 ms), Columns 43/43 (578 ms), saved & reopened in `Reviteer 3D` (`5,828,608` bytes, 129 visible walls, 172 visible elements). Omissions: `375 excluded`, `Ignored layers: 0, DIM, SECTION, ST-VOID`, `Missing: Doors, Windows, Floors, Rooms`, fallback column family `UC-Universal Columns-Column: UC#x#x#`, missing wall type `Exterior 200mm` duplicated from `Generic - 200mm`. |
| `01-bilingual-architecture.dxf` | Headless Golden + Packaged UI Offline | 61.04 ms | 11.8 ms | 22 / 3 / 8 | Byte-identical `SemanticBuildingModel`, `mm` scale (`InsUnits=4`), EN/AR text (`مجلس رجال`, `LIVING HALL`, `SBC 602`, `كود البناء السعودي`), cancel & retry preview, < 2s latency. |
| `02-multi-storey-plans.dxf` | Headless Golden + Packaged UI Offline | 50.79 ms | 10.1 ms | 33 / 0 / 3 | 3 stacked levels (`0`, `3600`, `7200` mm), >= 12 walls, region isolation/omissions verified. |
| `03-xrefs/host.dxf` | Headless Golden + Coordination | — (Blocked in UI) | — | — | Nested scaled `refs/core.dxf` + `refs/grid.dxf` resolved with namespaced colliding `COL_TYP`; `MissingXref` (`missing-site.dxf`) and `XrefCycle` (`cycle-a.dxf` <-> `cycle-b.dxf`) surfaced and block build. |
| `04-survey-offsets.dxf` | Headless Golden + Packaged UI Offline | 70.13 ms | 36.8 ms | 10 / 0 / 3 | `1000` mm/unit (Meters), Riyadh UTM (`467500m, 2732100m, 620m`, `15°`) rebased to local origin and inverted to `< 1e-6` precision for `CP-1`/`CP-2`. |
| `05-mixed-details.dxf` | Headless Golden + Packaged UI Offline | 43.16 ms | 8.0 ms | 17 / 2 / 9 | Amber `UNMAPPED_LAYER` and `AMBIGUOUS_MAPPING` diagnostics for `A-DETL-SEC`, `A-HATCH`, `G-LEGEND`, `A-DIMS`, and `ARC` (`A-DETL-ARC`). |
| `06-missing-families.dxf` | Headless Golden + Packaged UI Offline | 40.64 ms | 8.4 ms | 11 / 3 / 4 | Surfaces `DOOR_CUSTOM_ARCHWAY_999`, `WIN_CURTAIN_LOUVER_MISSING`, and omits unhosted `DOOR_ORPHAN_800` instead of silent placement. |

### Release Dependencies & Unsupported Workflows

- **Crash Recovery & Diagnostic Zip:** Tracked in **#39** — Revit process watchdog, pipe heartbeat recovery, and anonymized diagnostic zip exporter.
- **Zero-Admin Per-User Installer:** Tracked in **#40** — Inno Setup per-user `%AppData%\Autodesk\Revit\Addins\{Year}` installer with Revit 2025–2027 `.NET 8`/`.NET 10` auto-detection.
- **Security & Async Audit:** Tracked in **#41** — Full CSP, DPAPI, Named Pipe ACLs, and subprocess hardening audit.
- **Interactive QA Report & Export:** Tracked in **#38**.
- **Explicitly Unsupported / Gated Workflows:**
  - Builds with unresolved `MissingXref` or `XrefCycle` diagnostics are blocked at coordination preflight.
  - `ARC` / polyline bulge geometry (`#66`), hosted doors/windows from block/linework candidates (`#65`), and slabs/shafts/roofs (`#67`) have dedicated open stories; unhosted openings are omitted with warnings.
  - Live Revit build/reopen is unavailable in offline (`--revitClosed`) mode; offline mode validates and renders 2D/3D preview only.
  - Live Revit 2027 shared-coordinate/control-point round-trip after `RevitBridge` reload is tracked in **#64** (OPEN).
