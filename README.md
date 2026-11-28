# Reviteer

Reviteer is a local-first desktop engineering and BIM/CAD interoperability platform built on a **Vertical Slice Architecture (VSA)** and a **Day-1 Complete Foundation**.

## Architecture Overview (VSA)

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
npm install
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
