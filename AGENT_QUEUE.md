# Agent Queue
Updated UTC: 2026-12-05 09:43:02 | Active: Sprint 6: AI-Assisted CAD-to-Revit Pilot | Ready: 2 | Figma Gate: 0 | Blocked: 0 | Done: 61/63

## No milestone — Epic None (11/11 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#60](https://github.com/Yousef-Hegazy/Reviteer/issues/60) | Implement CAD TEXT/MTEXT/ATTRIB end-to-end: 2D labels, entity dispositions, room matching, and Revit TextNotes | DONE | Gemini · High |  | Unknown |  |
| [#61](https://github.com/Yousef-Hegazy/Reviteer/issues/61) | Verify live Revit 2027 TextNote export and saved/reopened RVT round-trip | DONE | Codex · Med |  | Unknown |  |
| [#62](https://github.com/Yousef-Hegazy/Reviteer/issues/62) | Add legacy xarb.shx Arabic SHX cipher transliteration during CAD text normalization | DONE | Codex · Med |  | Unknown |  |
| [#63](https://github.com/Yousef-Hegazy/Reviteer/issues/63) | Fix CAD coordination intake: roles, units, known-distance check, trusted XREFs, namespaces, and Revit shared coordinates | DONE | Gemini · High | FR-01, FR-04, NFR-01, NFR-07, SEC-03 | Unknown |  |
| [#64](https://github.com/Yousef-Hegazy/Reviteer/issues/64) | Verify live Revit 2027 shared coordinates and control-point round-trip after RevitBridge reload | DONE | Codex · Med |  | Unknown |  |
| [#69](https://github.com/Yousef-Hegazy/Reviteer/issues/69) | Coordination Handoff: RVT Linking at Validated Coordinates & Revised DWG Diff/Preservation | DONE | Codex · Med | FR-16, NFR-04, NFR-07 | Unknown |  |
| [#70](https://github.com/Yousef-Hegazy/Reviteer/issues/70) | Classify sheet regions by title and geometry, distinguish role exclusions, and stack TextNotes/rooms per level | DONE | Codex | FR-01, FR-02, FR-05, FR-06, FR-11, FR-12, NFR-01, NFR-07, NFR-09 | Unknown |  |
| [#71](https://github.com/Yousef-Hegazy/Reviteer/issues/71) | Verify reopened RVT per-level TextNote ownership, wall-aligned positions, and visible annex floor plan after RevitBridge reload | DONE | Codex | FR-02, FR-05, FR-06, FR-12 | Unknown |  |
| [#73](https://github.com/Yousef-Hegazy/Reviteer/issues/73) | Fix Units & Alignment coordination drawer scrolling, visible triggers, warning actions, and focus return | DONE | Gemini |  | Unknown |  |
| [#74](https://github.com/Yousef-Hegazy/Reviteer/issues/74) | Fix Pre-Flight Exceptions layout, layer-grouped text dispositions with SHX grouping & undo, Region 4 reachability, and Partial export status | DONE | Gemini · Med | FR-01, FR-04, FR-12, NFR-01, NFR-07, NFR-09 | Unknown |  |
| [#75](https://github.com/Yousef-Hegazy/Reviteer/issues/75) | Extract DWG stair core across storeys, place native Revit stairs, and verify per-storey parity and views | DONE | Codex | FR-06, FR-07, FR-14, FR-16, NFR-04, NFR-07 | Unknown |  |

## Sprint 0: Foundation & De-Risking Spikes — Epic [#2](https://github.com/Yousef-Hegazy/Reviteer/issues/2) (10/10 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#8](https://github.com/Yousef-Hegazy/Reviteer/issues/8) | S0-01 / Canonical DTOs (RawCadGraph, SemanticBuildingModel, FirmProfile) + Automated C#-to-TS Generation | DONE | Codex · Med | NFR-07, NFR-08 | ALL Sprint 0 | Reviteer.Contracts/, tools/Reviteer.ContractGen/, UI/shared/contracts/generated.ts |
| [#9](https://github.com/Yousef-Hegazy/Reviteer/issues/9) | S0-02 / Spike A1 — Async ACadSharp Ingestion Slice (Layers, Entities, Blocks, Attributes, Texts) | DONE | Codex · Med | FR-01, FR-02, NFR-01, NFR-02 | #10, #11 | Reviteer.Ingestion/Features/AcadSharpImport/, tests/Reviteer.Tests.Golden/ |
| [#10](https://github.com/Yousef-Hegazy/Reviteer/issues/10) | S0-03 / Spike A2 — Unit/$INSUNITS Auto-Detection, UTM Origin Rebasing & Day-1 Arabic SHX/BiDi Normalizer | DONE | Codex · Med | FR-04, FR-05, NFR-07 | #9, #11 | Reviteer.Ingestion/Features/Normalization/, tests/Reviteer.Tests.Geometry/ |
| [#11](https://github.com/Yousef-Hegazy/Reviteer/issues/11) | S0-04 / Spike A3 — Local Fallback Detector (accoreconsole.exe & User ODA via Safe ArgumentList) | DONE | Codex · Med | FR-03, SEC-05, NFR-01 | #9, #10 | Reviteer.Ingestion/Features/FallbackChain/ |
| [#12](https://github.com/Yousef-Hegazy/Reviteer/issues/12) | S0-05 / Spike B1 — Async Double-Line Wall Pairing & Centerline Solver (NetTopologySuite + Clipper2) | DONE | Codex · Med | FR-06, NFR-01, NFR-02, NFR-07 | #13 | Reviteer.GeometryEngine/Features/WallCenterlines/, tests/Reviteer.Tests.Geometry/ |
| [#13](https://github.com/Yousef-Hegazy/Reviteer/issues/13) | S0-06 / Spike B2 — Gap Healing, L/T/X Corner Noding & Door/Window Host Snapping + Golden Tests | DONE | Codex · Med | FR-06, NFR-02, NFR-07 | #12 | Reviteer.GeometryEngine/Features/OpeningsAndJoins/, tests/Reviteer.Tests.Geometry/, tests/Reviteer.Tests.Golden/ |
| [#14](https://github.com/Yousef-Hegazy/Reviteer/issues/14) | S0-07 / Spike C1 — ACL-Restricted Named Pipe IPC (Current-User SID) & Photino Async Client | DONE | Codex · Med | FR-13, SEC-02, NFR-01 | #15 | Reviteer.Desktop/Features/RevitIpc/, Reviteer.RevitBridge/Features/NamedPipeServer/ |
| [#15](https://github.com/Yousef-Hegazy/Reviteer/issues/15) | S0-08 / Spike C2 — Multi-Targeted RevitBridge (net8.0-windows;net10.0-windows), ExternalEvent & IFailuresPreprocessor | DONE | Codex · Med | FR-13, FR-14, NFR-05 | #14, #17 | Reviteer.RevitBridge/Features/ExecutionHost/, tests/Reviteer.Tests.Revit/ |
| [#16](https://github.com/Yousef-Hegazy/Reviteer/issues/16) | S0-09 / Spike D1 — Local PdfPig + RapidOcrNet Benchmark Harness on KSA Office PDFs | DONE | Codex · Med | FR-10, NFR-01 | None | Reviteer.Standards/Features/PdfOcrBenchmark/, tests/Reviteer.Tests.Golden/ |
| [#17](https://github.com/Yousef-Hegazy/Reviteer/issues/17) | S0-10 / Spike D2 — Revit Chained ReferenceArray Dimensions & Collision-Checked Tag Prototype | DONE | Codex · Med | FR-15, NFR-04 | #15 | Reviteer.RevitBridge/Features/AnnotationPrototype/, tests/Reviteer.Tests.Revit/ |

## Sprint 1: Single-Floor Vertical Slice — Epic [#3](https://github.com/Yousef-Hegazy/Reviteer/issues/3) (7/7 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#18](https://github.com/Yousef-Hegazy/Reviteer/issues/18) | S1-01 / Deterministic Rule Mapper & FirmProfile Loader (Reviteer.Standards + Reviteer.Enrichment) | DONE | Codex · Med | FR-08, FR-09, NFR-07 | None | Reviteer.Standards/Features/ProfileLoader/, Reviteer.Enrichment/Features/DeterministicMapping/ |
| [#19](https://github.com/Yousef-Hegazy/Reviteer/issues/19) | S1-02 / Single-Floor Slab/Column/Room Polygonization & SemanticBuildingModel Builder | DONE | Codex · Med | FR-06, NFR-01, NFR-02, NFR-07 | None | Reviteer.GeometryEngine/Features/SingleFloorModel/ |
| [#20](https://github.com/Yousef-Hegazy/Reviteer/issues/20) | S1-03 / Multi-Pass Revit Builder Commands (Levels, Grids, Walls, Columns, Floors, Openings, Rooms) | DONE | Codex · Med | FR-14, NFR-04, NFR-05 | #23 | Reviteer.RevitBridge/Features/ModelBuilder/ |
| [#21](https://github.com/Yousef-Hegazy/Reviteer/issues/21) | S1-04 / Photino Async Pipeline Facade + Channel<T> Progress Streaming & Allowlisted Path Guard | DONE | Codex · Med | FR-01, FR-13, NFR-01, SEC-03 | None | Reviteer.Desktop/Features/ConversionPipeline/ |
| [#22](https://github.com/Yousef-Hegazy/Reviteer/issues/22) | S1-05 / Minimal Photino React UX Slice — Drag-and-Drop DWG, Profile Picker, TanStack Query Pipeline & Live Progress | DONE | Gemini · Med | FR-01, FR-13, NFR-01, NFR-09 | None | UI/features/project-import/ |
| [#23](https://github.com/Yousef-Hegazy/Reviteer/issues/23) | S1-06 / Bundled Starter .rte Template Verification & Single-Floor End-to-End Smoke Test | DONE | Codex · Med | FR-14, NFR-04, NFR-07 | #20 | templates/, tests/Reviteer.Tests.Revit/Features/SingleFloorSmoke/ |
| [#43](https://github.com/Yousef-Hegazy/Reviteer/issues/43) | S1-07: Environment Health Check — Startup ODA Alert & Async winget Bootstrap/Installer | DONE | Codex · Med | FR-03, NFR-01, NFR-09, SEC-05 | None | Reviteer.Desktop/Features/EnvironmentHealth/, UI/features/environment-health/ |

## Sprint 2: Unified 2D/3D R3F Viewer & Exception UX — Epic [#4](https://github.com/Yousef-Hegazy/Reviteer/issues/4) (6/6 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#24](https://github.com/Yousef-Hegazy/Reviteer/issues/24) | S2-01 / Web Worker Batched Float32Array Geometry Builder for CAD & Extruded 3D Walls/Openings | DONE | Gemini · Med | FR-11, NFR-01, NFR-03 | #25 | UI/features/viewport-3d/workers/ |
| [#25](https://github.com/Yousef-Hegazy/Reviteer/issues/25) | S2-02 / Unified R3F 2D Orthographic + 3D Perspective Viewport (frameloop=demand, 60 FPS, Layer Toggles) | DONE | Gemini · Med | FR-11, NFR-01, NFR-03 | #24 | UI/features/viewport-3d/ |
| [#26](https://github.com/Yousef-Hegazy/Reviteer/issues/26) | S2-03 / Traffic-Light Pre-Flight Diagnostics Engine (Green Auto-Build vs Amber Deviations) | DONE | Codex · Med | FR-12, NFR-01, NFR-07 | None | Reviteer.Enrichment/Features/PreflightDiagnostics/ |
| [#27](https://github.com/Yousef-Hegazy/Reviteer/issues/27) | S2-04 / Interactive Amber Exception Drawer + Tier 1/2/3 Visual Remapping & Override Controls | DONE | Gemini · Med | FR-12, NFR-01, NFR-09 | #28 | UI/features/preflight-exceptions/ |
| [#28](https://github.com/Yousef-Hegazy/Reviteer/issues/28) | S2-05 / Full Bilingual EN (LTR) & AR (RTL) Localization + Light/Dark Theme Polish Across Shell & Slices | DONE | Gemini · Med | NFR-09, FR-05 | #27 | UI/shared/i18n/, UI/shared/theme/ |
| [#44](https://github.com/Yousef-Hegazy/Reviteer/issues/44) | S2-06: Desktop Host Interactive IPC Wiring (Browse, Profiles, Validate, Preview) & Dev Revit .addin Script | DONE | Codex · Med | FR-01, FR-08, FR-11, FR-12, FR-13, NFR-01, SEC-03 | None | Reviteer.Desktop/Features/ConversionPipeline/, scripts/register-revit-dev.ps1 |

## Sprint 3: Multi-Story, KSA Standards & PDF/OCR Importer — Epic [#5](https://github.com/Yousef-Hegazy/Reviteer/issues/5) (10/10 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#29](https://github.com/Yousef-Hegazy/Reviteer/issues/29) | S3-01 / Multi-Floor Stacking, Basepoint Alignment, Shafts, Roofs & Najdi Parapet Solver | DONE | Codex · Med | FR-06, FR-09, NFR-02 | None | Reviteer.GeometryEngine/Features/MultiStoryStacking/ |
| [#30](https://github.com/Yousef-Hegazy/Reviteer/issues/30) | S3-02 / 3-Tier Height Resolution Cascade (Elevation/Schedule Extract -> Profile Defaults -> Level Binding) | DONE | Codex · Med | FR-07, NFR-07 | #31 | Reviteer.Enrichment/Features/HeightCascade/ |
| [#31](https://github.com/Yousef-Hegazy/Reviteer/issues/31) | S3-03 / KSA Central Najdi + SBC 1101 Compliance Advisory Rules & Partner-Office Profile Pack | DONE | Codex · Med | FR-08, FR-09 | #30 | Reviteer.Standards/Features/KsaPresets/, Reviteer.Enrichment/Features/ComplianceAdvisories/ |
| [#32](https://github.com/Yousef-Hegazy/Reviteer/issues/32) | S3-04 / Async PDF Standards Importer (PdfPig + RapidOcrNet + Conditional Cloud OCR Proxy Seam) | DONE | Codex · Med | FR-10, NFR-01, SEC-01, SEC-04 | None | Reviteer.Standards/Features/PdfImporter/ |
| [#33](https://github.com/Yousef-Hegazy/Reviteer/issues/33) | S3-05 / Standards Profile Manager & Human-in-the-Loop PDF Rule Confirmation UI Slice | DONE | Gemini · Med | FR-08, FR-10, NFR-01, NFR-09 | None | UI/features/standards-profiles/ |
| [#45](https://github.com/Yousef-Hegazy/Reviteer/issues/45) | S3-06: Desktop Host Standards Profile Save, PDF Importer & Multi-Story IPC Wiring | DONE | Codex · Med | FR-06, FR-07, FR-08, FR-10, NFR-01, SEC-03 | #44 | Reviteer.Desktop/Features/ConversionPipeline/, Reviteer.Desktop/Features/StandardsIpc/ |
| [#65](https://github.com/Yousef-Hegazy/Reviteer/issues/65) | Extract hosted doors/windows from blocks, attributes, and linework candidates with uncertain/unhosted review | DONE | Codex · Med | FR-06, FR-07, NFR-01, NFR-07 | Unknown |  |
| [#66](https://github.com/Yousef-Hegazy/Reviteer/issues/66) | Support ARC and polyline bulge geometry and detect silently dropped source entities | DONE | Codex · Med | FR-06, NFR-07, NFR-08 | Unknown |  |
| [#67](https://github.com/Yousef-Hegazy/Reviteer/issues/67) | Wire supported slabs, shafts, and roofs through preview and Revit creation with explicit review for missing evidence | DONE | Codex · Med | FR-06, FR-07, FR-13, NFR-07 | Unknown |  |
| [#68](https://github.com/Yousef-Hegazy/Reviteer/issues/68) | S3-06b: Desktop Host Standards Profile Save, PDF Importer & Presets IPC Wiring | DONE | Codex · Med | FR-08, FR-10, NFR-01, SEC-03 | Unknown | Reviteer.Desktop/Features/StandardsIpc/ |

## Sprint 4: Automated Documentation & Sheet Packaging — Epic [#6](https://github.com/Yousef-Hegazy/Reviteer/issues/6) (5/5 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#34](https://github.com/Yousef-Hegazy/Reviteer/issues/34) | S4-01 / Automated Floor Plans, Roof Plan, 4 Elevations, Cross Sections & View Templates | DONE | Codex · Med | FR-15, NFR-04 | #37 | Reviteer.RevitBridge/Features/ViewGeneration/ |
| [#35](https://github.com/Yousef-Hegazy/Reviteer/issues/35) | S4-02 / Automated Door, Window, Room & Wall Schedules Generation | DONE | Codex · Med | FR-15, NFR-04 | #37 | Reviteer.RevitBridge/Features/ScheduleGeneration/ |
| [#36](https://github.com/Yousef-Hegazy/Reviteer/issues/36) | S4-03 / Deterministic Chained Dimensioning & Collision-Avoiding Tag Placement Engine | DONE | Codex · Med | FR-15, NFR-04, NFR-07 | None | Reviteer.RevitBridge/Features/DimensionAndTag/ |
| [#37](https://github.com/Yousef-Hegazy/Reviteer/issues/37) | S4-04 / Automated A1/A3 Titleblock Sheet Viewport Packing | DONE | Codex · Med | FR-15, NFR-04 | #34, #35 | Reviteer.RevitBridge/Features/SheetPacking/ |
| [#38](https://github.com/Yousef-Hegazy/Reviteer/issues/38) | S4-05 / Interactive Round-Trip QA & Compliance Report Viewer + PDF/HTML/JSON Export Slice | DONE | Gemini · Med | FR-16, NFR-01, NFR-09 | None | UI/features/qa-reports/ |

## Sprint 5: Commercial Packaging, Security Audit & KSA Beta — Epic [#7](https://github.com/Yousef-Hegazy/Reviteer/issues/7) (4/4 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#39](https://github.com/Yousef-Hegazy/Reviteer/issues/39) | S5-01 / Revit Process Watchdog, Heartbeat Crash Recovery & Anonymized Diagnostic Zip Exporter | DONE | Codex · Med | NFR-07, SEC-02 | None | Reviteer.Desktop/Features/ProcessWatchdog/ |
| [#40](https://github.com/Yousef-Hegazy/Reviteer/issues/40) | S5-02 / Zero-Admin Per-User Installer (Inno Setup) with Revit 2025-2027 .NET 8/.NET 10 Auto-Detection | DONE | Codex · Med | NFR-04, NFR-05, NFR-06 | None | installer/ |
| [#41](https://github.com/Yousef-Hegazy/Reviteer/issues/41) | S5-03 / Full Security & Async Hardening Audit (CSP, DPAPI, Named Pipe ACLs, Subprocess Hardening) | DONE | Codex · Med | SEC-01, SEC-02, SEC-03, SEC-04, SEC-05, NFR-01 | #42 | tests/Reviteer.Tests.Golden/SecurityAudit/, scripts/ |
| [#42](https://github.com/Yousef-Hegazy/Reviteer/issues/42) | S5-04 / KSA Real-Project Golden-File Regression Suite & Release 1.0 Packaging Checklist | DONE | Gemini · Med | NFR-02, NFR-03, NFR-04, NFR-07 | #41 | tests/Reviteer.Tests.Golden/KsaRegression/, README.md |

## Sprint 6: AI-Assisted CAD-to-Revit Pilot — Epic [#76](https://github.com/Yousef-Hegazy/Reviteer/issues/76) (8/10 Done)

| Issue | Story | Status | Model | Req | Lock (Do Not Pair) | Owned Slice |
| --- | --- | --- | --- | --- | --- | --- |
| [#77](https://github.com/Yousef-Hegazy/Reviteer/issues/77) | S6-01 / AI privacy and Revit readiness contract | DONE | Codex · Med | FR-13, FR-16, FR-17, FR-18, FR-19, NFR-07, NFR-11, NFR-12, NFR-13, NFR-14, NFR-15, SEC-01, SEC-02, SEC-03, SEC-04 | None with isolated worktrees and coordinated shared writes | docs/, Reviteer.Contracts/ |
| [#78](https://github.com/Yousef-Hegazy/Reviteer/issues/78) | S6-02 / Free and Pro allowance decision | DONE | Codex · Med | FR-16, FR-22, FR-23, NFR-12, NFR-15, SEC-01, SEC-04 | None with isolated worktrees and coordinated shared writes | docs/ |
| [#79](https://github.com/Yousef-Hegazy/Reviteer/issues/79) | S6-03 / Scoped local MCP tools for build and QA | DONE | Codex · Med | FR-06, FR-13, FR-16, FR-18, FR-20, NFR-01, NFR-07, NFR-13, NFR-14, SEC-02, SEC-03, SEC-04 | None with isolated worktrees and coordinated shared writes | Reviteer.Desktop/Features/, Reviteer.Contracts/ |
| [#80](https://github.com/Yousef-Hegazy/Reviteer/issues/80) | S6-04 / DeepSeek and user-owned provider profiles | DONE | Codex · Med | FR-22, NFR-01, NFR-11, NFR-13, NFR-14, SEC-01, SEC-03, SEC-04 | None with isolated worktrees and coordinated shared writes | Reviteer.Desktop/Features/, Reviteer.Contracts/ |
| [#81](https://github.com/Yousef-Hegazy/Reviteer/issues/81) | S6-05 / Managed AI budget admission and accounting | DONE | Codex · Med | FR-18, FR-23, NFR-01, NFR-07, NFR-12, NFR-13, NFR-14, SEC-01, SEC-04 | None with isolated worktrees and coordinated shared writes | Reviteer.Desktop/Features/, Reviteer.Contracts/ |
| [#82](https://github.com/Yousef-Hegazy/Reviteer/issues/82) | S6-06 / Evidence-based Civil/BIM conversion skills | DONE | Codex · Med | FR-06, FR-08, FR-12, FR-16, FR-19, FR-20, NFR-07, NFR-11, NFR-12, NFR-13, SEC-04 | None with isolated worktrees and coordinated shared writes | Reviteer.Enrichment/, Reviteer.Desktop/Features/ |
| [#83](https://github.com/Yousef-Hegazy/Reviteer/issues/83) | S6-07 / Template picker and OCR-assisted standards review | DONE | Gemini · Med | FR-08, FR-10, FR-12, FR-21, NFR-01, NFR-09, NFR-11, NFR-14, SEC-01, SEC-04 | None with isolated worktrees and coordinated shared writes | UI/features/standards/, Reviteer.Desktop/Features/ |
| [#84](https://github.com/Yousef-Hegazy/Reviteer/issues/84) | S6-08 / Simplified chat and Advanced mode handoff | DONE | Gemini · Med | FR-08, FR-12, FR-13, FR-16, FR-17, FR-18, FR-20, FR-21, FR-22, FR-23, NFR-01, NFR-09, NFR-11, NFR-13, SEC-03, SEC-04 | None with isolated worktrees and coordinated shared writes | UI/features/, UI/shared/ |
| [#85](https://github.com/Yousef-Hegazy/Reviteer/issues/85) | S6-09 / Packaged end-to-end and private engineering pilot | READY | Codex · Med | FR-13, FR-16, FR-17, FR-18, FR-20, FR-23, NFR-01, NFR-07, NFR-09, NFR-11, NFR-12, NFR-13, NFR-14, NFR-15, SEC-01, SEC-04 | None with isolated worktrees and coordinated shared writes | scripts/, tests/, docs/ |
| [#86](https://github.com/Yousef-Hegazy/Reviteer/issues/86) | S6-10 / In-app Better Auth sign-in, device entitlement, and one-step Simplified Send | READY | — · Med | FR-22, FR-23, FR-24, NFR-11, NFR-12, NFR-13, NFR-14, SEC-01, SEC-03 | Unknown | reviteer-managed-ai-gateway/src/, Reviteer.Contracts/, Reviteer.Desktop/Features/AiProviders/, UI/features/guided-conversion/, UI/features/health-shell/ |

Gate 1 (Story): `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1` | Gate 2 (Sprint): `powershell -ExecutionPolicy Bypass -File scripts/verify-sprint.ps1`
Playbook Prompts: See AGENT_PLAYBOOK.md
