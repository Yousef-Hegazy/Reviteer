# Reviteer — Data Architecture, Compliance & AI-Agent Sprint Blueprint

**Purpose:** Single technical source of truth for data contracts, deterministic pipeline stages, licensing/regulatory compliance boundaries, repository layout, and sprint execution for **Codex Terra** and **Gemini Hydrogen**.

---

## 1. End-to-End System & Data Flow

```text
[DWG / DXF / PDF Standards]
         │
         ▼
┌──────────────────────────────────────────────────────────────────────┐
│ STAGE 1: Ingestion (CadToRevit.Ingestion — Pure .NET 10)             │
│  • ACadSharp (primary) -> Local CLI/Revit fallback                   │
│  • Unit/Origin normalization + Arabic BiDi/SHX text cleanup          │
│  • Output: RawCadGraph (immutable JSON / in-memory model)            │
└────────────────────────────────┬─────────────────────────────────────┘
                                 │
                                 ▼
┌──────────────────────────────────────────────────────────────────────┐
│ STAGE 2: Deterministic Geometry Engine (CadToRevit.GeometryEngine)   │
│  • NetTopologySuite (spatial R-tree, line noding, polygonization)    │
│  • Clipper2 (wall centerline offsets, union/boolean slab loops)      │
│  • Output: Unenriched Topology + Pre-Flight Diagnostics              │
└────────────────────────────────┬─────────────────────────────────────┘
                                 │
                                 ▼
┌──────────────────────────────────────────────────────────────────────┐
│ STAGE 3: Enrichment & Standards (CadToRevit.Enrichment)              │
│  • Applies FirmProfile (e.g., KSA-Najdi-Riyadh + SBC 1101 rules)     │
│  • 3-Tier Height Cascade (Extracted -> Profile Default -> Binding)   │
│  • [v2 Hook]: Drop-in AI Schedule/Layer Classifier interface here     │
│  • Output: SemanticBuildingModel (v1 Canonical Schema)               │
└────────────────────────────────┬─────────────────────────────────────┘
                                 │
                                 ▼
┌──────────────────────────────────────────────────────────────────────┐
│ STAGE 4: Photino + React/R3F UI (CadToRevit.Desktop)                 │
│  • Unified Three.js / React Three Fiber 2D Ortho + 3D Persp Preview  │
│  • Green (auto-proceed) / Amber (visual exception drawer)            │
└────────────────────────────────┬─────────────────────────────────────┘
                                 │ Windows Named Pipe (\\.\pipe\reviteer-{pid})
                                 │ Length-prefixed JSON / MessagePack RPC
                                 ▼
┌──────────────────────────────────────────────────────────────────────┐
│ STAGE 5: Thin Revit Worker (CadToRevit.RevitBridge)                  │
│  • Multi-targeted: net8.0-windows + net10.0-windows (Revit 2025–27)  │
│  • Multi-pass Transactions + Dialog/Failure Suppression              │
│  • Output: Native .rvt + Sheets + BuildReport.json                   │
└──────────────────────────────────────────────────────────────────────┘
```

---

## 2. Canonical Data Contracts (`CadToRevit.Contracts`)

All units inside internal canonical schemas are strictly **SI Metric (millimeters `mm` for lengths/coordinates, square meters `m²` for areas, degrees `deg` for rotations)** regardless of source CAD units, converted to Revit's internal decimal feet *only* inside `RevitBridge`.

### 2.1 `RawCadGraph` (Stage 1 Output)
```json
{
  "schemaVersion": "1.0.0",
  "sourceFiles": [
    { "path": "GF_Plan.dwg", "role": "FloorPlan", "ingestionProvider": "ACadSharp" }
  ],
  "detectedUnits": "Millimeters",
  "unitConfidence": 0.98,
  "originOffsetMm": { "x": 467200000.0, "y": 2734500000.0, "z": 0.0 },
  "layers": [
    { "name": "A-WALL-EXT", "colorIndex": 1, "isFrozen": false, "entityCount": 142 }
  ],
  "entities": [
    {
      "id": "cad_001",
      "type": "Polyline",
      "layer": "A-WALL-EXT",
      "pointsMm": [[0, 0], [12000, 0]],
      "isClosed": false,
      "sourceFile": "GF_Plan.dwg"
    }
  ],
  "blocks": [
    {
      "id": "blk_042",
      "name": "DOOR_90_SINGLE",
      "layer": "A-DOOR",
      "insertMm": [4500, 0],
      "rotationDeg": 0,
      "scale": [1, 1, 1],
      "attributes": { "MARK": "D01", "WIDTH": "900", "HEIGHT": "2200" }
    }
  ],
  "texts": [
    {
      "id": "txt_011",
      "rawText": "مجلس رجال",
      "normalizedText": "مجلس رجال",
      "positionMm": [3200, 4100],
      "layer": "A-AREA-IDEN",
      "heightMm": 250
    }
  ]
}
```

### 2.2 `SemanticBuildingModel` (Stage 3 Output — Revit Execution Contract)
```json
{
  "schemaVersion": "1.0.0",
  "projectInfo": {
    "name": "Riyadh_Villa_01",
    "profileId": "ksa-najdi-villa-transitional-v1",
    "templatePath": "%LOCALAPPDATA%/Reviteer/Templates/Reviteer_KSA_Najdi_2027.rte"
  },
  "levels": [
    { "id": "lvl_0", "name": "Level 0 - Ground", "elevationMm": 0, "heightSource": "Extracted" },
    { "id": "lvl_1", "name": "Level 1 - First", "elevationMm": 3600, "heightSource": "ProfileDefault" },
    { "id": "lvl_2", "name": "Level 2 - Roof", "elevationMm": 7000, "heightSource": "ProfileDefault" }
  ],
  "grids": [
    { "id": "grd_A", "label": "A", "startMm": [0, -2000], "endMm": [0, 18000] }
  ],
  "walls": [
    {
      "id": "w_001",
      "startMm": [0, 0],
      "endMm": [12000, 0],
      "thicknessMm": 300,
      "isExterior": true,
      "baseLevelId": "lvl_0",
      "topLevelId": "lvl_1",
      "baseOffsetMm": 0,
      "topOffsetMm": 0,
      "revitWallType": "KSA_Najdi_Ext_Insulated_300mm",
      "sourceCadIds": ["cad_001", "cad_002"]
    }
  ],
  "openings": [
    {
      "id": "op_001",
      "category": "Door",
      "hostWallId": "w_001",
      "locationMm": [4500, 0],
      "widthMm": 1000,
      "heightMm": 2200,
      "sillHeightMm": 0,
      "handFlipped": false,
      "facingFlipped": false,
      "mark": "D01",
      "revitFamily": "Reviteer_Door_Single",
      "revitType": "1000x2200mm",
      "heightSource": "Extracted"
    }
  ],
  "columns": [],
  "floors": [
    {
      "id": "flr_001",
      "levelId": "lvl_0",
      "revitFloorType": "Generic_Slab_200mm",
      "outerLoopMm": [[0, 0], [12000, 0], [12000, 15000], [0, 15000]],
      "openingLoopsMm": []
    }
  ],
  "rooms": [
    {
      "id": "rm_001",
      "levelId": "lvl_0",
      "name": "مجلس رجال",
      "number": "101",
      "pointMm": [3200, 4100],
      "computedAreaM2": 28.4
    }
  ],
  "documentationPlan": {
    "generateFloorPlans": true,
    "generateElevations": true,
    "generateSections": 2,
    "generateSchedules": ["Doors", "Windows", "Rooms"],
    "autoDimension": true,
    "autoTag": true,
    "sheetTitleblock": "Reviteer_A1_Metric_KSA"
  },
  "diagnostics": [
    {
      "id": "diag_01",
      "severity": "Amber",
      "code": "UNMAPPED_LAYER",
      "messageEn": "14 lines on layer 'WALL-TEMP' match 200mm walls.",
      "messageAr": "تم العثور على 14 خطاً في الطبقة 'WALL-TEMP' تطابق جدران 200 مم.",
      "affectedCadIds": ["cad_088"],
      "suggestedAction": "MapToWallType:Generic_200mm"
    }
  ]
}
```

### 2.3 `FirmProfile` (Standards, KSA Najdi Defaults & Customization Persistence)
```json
{
  "profileId": "ksa-najdi-villa-transitional-v1",
  "displayName": "KSA — Central Najdi Villa (Transitional)",
  "regionCode": "SA-RIYADH",
  "architecturalStyle": "Najdi",
  "adherenceTier": "Transitional",
  "defaults": {
    "floorToFloorGroundMm": 3600,
    "floorToFloorTypicalMm": 3400,
    "parapetHeightMm": 1200,
    "slabThicknessMm": 200,
    "doorHeadHeightMm": 2200,
    "windowSillHeightMm": 1000,
    "windowHeadHeightMm": 2200
  },
  "tolerances": {
    "wallGapHealMm": 50,
    "minWallThicknessMm": 80,
    "maxWallThicknessMm": 600,
    "wallThicknessSnapMm": 15,
    "parallelAngleToleranceDeg": 1.5
  },
  "complianceAdvisories": {
    "codeReference": "SBC 1101 + Saudi Architecture Characters Map (Najdi)",
    "maxGroundFloorHeightMm": 4500,
    "minBedroomAreaM2": 6.5,
    "maxSouthWestWwrPercent": 25.0,
    "frontSetbackMinMm": 3000,
    "sideRearSetbackMinMm": 2000,
    "maxGroundCoveragePercent": 75.0
  },
  "layerMappings": {
    "wallsExterior": ["A-WALL-EXT", "WALL-OUT", "جدار-خارجي"],
    "wallsInterior": ["A-WALL-INT", "WALL-IN", "جدار-داخلي"],
    "doors": ["A-DOOR", "DOORS", "ابواب"],
    "windows": ["A-GLAZ", "A-WIND", "شبابيك"],
    "columns": ["S-COLS", "A-COLS", "اعمدة"],
    "grids": ["S-GRID", "A-GRID", "محاور"],
    "roomText": ["A-AREA-IDEN", "ROOM-TEXT", "اسماء-الغرف"]
  },
  "wallThicknessCatalog": [
    { "minMm": 280, "maxMm": 330, "isExterior": true, "revitWallType": "KSA_Najdi_Ext_Insulated_300mm" },
    { "minMm": 185, "maxMm": 215, "isExterior": false, "revitWallType": "Generic_Block_200mm" },
    { "minMm": 90, "maxMm": 120, "isExterior": false, "revitWallType": "Generic_Partition_100mm" }
  ]
}
```

### 2.4 IPC Protocol (`RevitBridge` <-> `Photino`)
* **Transport:** Local Windows Named Pipe `\\.\pipe\reviteer-bridge-{revitYear}-{sessionId}`.
* **Framing:** 4-byte little-endian length prefix + UTF-8 JSON payload (strictly typed `IpcMessage<T>`).
* **Message Types:** `Handshake`, `Ping`, `ValidateTemplate`, `BuildModelRequest`, `ProgressEvent`, `WarningEvent`, `BuildModelResponse`, `OpenDocumentCommand`, `Shutdown`.

---

## 3. Compliance, Licensing & Data Governance

### 3.1 Open-Source License Hygiene Matrix (Commercial-Safe Core)
| Component | Library | License | Commercial Distribution Rule |
| :--- | :--- | :--- | :--- |
| Desktop Shell | `Photino.NET` | Apache-2.0 | Safe to bundle & ship commercially |
| CAD Parser | `ACadSharp` | MIT | Safe to bundle & ship commercially |
| Spatial Geometry | `NetTopologySuite` | BSD-3-Clause | Safe to bundle & ship commercially |
| Polygon Boolean/Offset | `Clipper2` | Boost-1.0 | Safe to bundle & ship commercially |
| PDF Extraction | `PdfPig` | Apache-2.0 | Safe to bundle & ship commercially |
| Offline OCR | `RapidOcrNet` + ONNX Runtime | Apache-2.0 / MIT | Safe to bundle & ship commercially |
| 2D/3D WebGL Viewer | `Three.js` + `React Three Fiber` + `Drei` | MIT | Safe to bundle & ship commercially |
| State & UI | `React`, `Zustand`, `Tailwind CSS` | MIT | Safe to bundle & ship commercially |
| Optional DWG Fallback | User's own AutoCAD / Free ODA File Converter | Proprietary | **Never bundled** in Reviteer installer; detected locally if already installed or user-directed to vendor download page |

### 3.2 Data Privacy & Local Storage
* **Zero Telemetry Default:** Architectural drawings are confidential client IP. Zero CAD geometry, project names, or PDFs ever leave the user's workstation in Release 1.
* **Local Storage Locations:**
  * User profiles & overrides: `%LOCALAPPDATA%\Reviteer\Profiles\`
  * Local SQLite job history & QA logs: `%LOCALAPPDATA%\Reviteer\reviteer.db`
  * Optional Office LAN Read-Only Sync Path: Configurable UNC folder (`\\server\BIM\ReviteerProfiles`) with offline local cache fallback.

---

## 4. Repository Structure (Optimized for Codex Terra & Gemini Hydrogen)

```text
reviteer/
├── src/
│   ├── Reviteer.Contracts/           # Shared DTOs + Build-time TS generator -> ui/src/types/generated.ts
│   ├── Reviteer.Ingestion/           # ICadIngestionProvider (ACadSharp + Fallbacks + Unit/Arabic normalizer)
│   ├── Reviteer.GeometryEngine/      # NetTopologySuite + Clipper2 wall/opening/slab/room solver
│   ├── Reviteer.Standards/           # FirmProfile loader, KSA Najdi/SBC presets, PdfPig + RapidOcrNet importer
│   ├── Reviteer.Enrichment/          # Deterministic mapper + 3-tier height cascade + v2 IAiEnricher seam
│   ├── Reviteer.Desktop/             # Photino.NET host + NamedPipeClient + Revit process manager
│   ├── Reviteer.Desktop.UI/          # React + TypeScript + Vite + Tailwind + Zustand + React Three Fiber
│   └── Reviteer.RevitBridge/         # Multi-targeted (net8.0-windows;net10.0-windows) Revit 2025–2027 add-in
├── templates/                        # Starter .rte templates (KSA_Najdi_Metric, Generic_Metric)
├── tests/
│   ├── Reviteer.Tests.Golden/        # Headless CI golden-file tests (real DWGs -> expected JSON snapshots)
│   ├── Reviteer.Tests.Geometry/      # Unit tests for wall joins, openings, tolerances, Arabic text
│   └── Reviteer.Tests.Revit/         # Automated local Revit smoke-test runner
└── docs/                             # Mirrors Gemini Notebook specs for repo-local agent context
```

---

## 5. AI-Agent Execution Sprint Plan (Sprints 0–5)

### Sprint 0: De-Risking Spikes & Monorepo Scaffold (Weeks 1–2)
* **Goal:** Prove the 4 riskiest assumptions on 5–10 real KSA `.dwg` files before building full UI.
* **Tasks:**
  1. Scaffold .NET 10 solution + React/Vite/Tailwind/R3F project + automated C# -> TypeScript contract generation.
  2. **Spike A (`Ingestion`):** Run `ACadSharp` against 10 real DWGs (including XREFs, dynamic blocks, Arabic text, far-from-origin coordinates); implement `ICadIngestionProvider` fallback detection.
  3. **Spike B (`GeometryEngine`):** Implement double-line wall centerline pairing, gap healing, corner noding, and door/window wall-snapping on 2 dense floorplans; assert outputs in `Reviteer.Tests.Golden`.
  4. **Spike C (`RevitBridge`):** Compile multi-targeted `net8.0-windows;net10.0-windows` add-in; verify Named Pipe RPC from Photino -> Revit 2025/2026/2027 with unattended `IFailuresPreprocessor` + `DialogBoxShowing` suppression.
  5. **Spike D (`Revit Documentation`):** Prototype chained exterior/grid `ReferenceArray` dimensions and basic collision-checked Room/Door tagging on one test floorplan.

### Sprint 1: Core Vertical Slice — Single Floor DWG to Native 3D `.rvt` (Weeks 3–5)
* **Goal:** End-to-end automated single-floor conversion (Levels, Grids, Walls, Columns, Doors, Windows, Floors, Rooms).
* **Deliverables:**
  * Complete `RawCadGraph` -> `SemanticBuildingModel` deterministic pipeline.
  * Multi-pass Revit Transaction Builder inside `RevitBridge` bound to bundled Starter `.rte`.
  * Basic Photino UI: Drag-and-drop file selector, active Profile selector (`KSA-Najdi` default), live progress bar, and "Open in Revit" action.

### Sprint 2: Unified 2D/3D R3F Viewer & Bounded Exception UX (Weeks 6–8)
* **Goal:** Make non-standard drawings effortless for non-tech-savvy architects.
* **Deliverables:**
  * Unified **Three.js + React Three Fiber** viewport (Orthographic 2D plan + Perspective 3D orbit toggle) with batched GPU geometry.
  * Traffic-Light Pre-Flight engine (Green auto-build vs. Amber visual highlight drawer).
  * Tier 1 & Tier 2 Customization UI: click amber elements to remap layer/family, editable Level/Height Summary strip, and custom `.rte` picker.
  * Full English (LTR) + Arabic (RTL) UI localization.

### Sprint 3: Multi-Story Coordination, KSA Najdi/SBC Presets & PDF/OCR Importer (Weeks 9–11)
* **Goal:** Full multi-story buildings + KSA market differentiation + custom firm standards onboarding.
* **Deliverables:**
  * Multi-file floorplan stacking (grid/basepoint alignment across Basement, Ground, First, Roof/Annex), shafts, roofs, and Najdi stepped parapets.
  * 3-Tier Height Cascade (companion elevation DWG datum parser + CAD schedule/text regex parser + KSA profile defaults).
  * KSA Najdi + SBC 1101 advisory compliance evaluator (ceiling heights, bedroom areas, WWR advisory, setback/coverage ratios).
  * Offline Standards Importer (`PdfPig` + `RapidOcrNet`) with interactive review table -> `.reviteer-profile.json`.

### Sprint 4: Automated Documentation Engine & Sheet Packaging (Weeks 12–14)
* **Goal:** Automated views, dimensions, schedules, tags, and print-ready sheet composition.
* **Deliverables:**
  * Automated generation of Floor Plans, Roof Plan, 4 Elevations, and Cross Sections with View Templates applied.
  * Automated Door, Window, and Room Schedules.
  * Deterministic exterior/interior dimension chains + non-overlapping tag solver.
  * Automated Viewport packing onto A1/A3 titleblocks + Round-Trip QA & Compliance Report (PDF/HTML export).

### Sprint 5: Commercial Packaging, Multi-Version Hardening & Beta Pilot (Weeks 15–17)
* **Goal:** Zero-friction Windows installer and production readiness for external firms.
* **Deliverables:**
  * Single Windows installer (Inno Setup / WiX) auto-detecting Revit 2025/2026/2027 + `.NET 8`/`.NET 10` patch levels, installing per-user add-ins silently (plus optional Enterprise all-users MSI respecting Revit 2027's `Program Files` add-in path).
  * Watchdog crash recovery + anonymized diagnostic bundle exporter.
  * Beta pilot across 5–10 real KSA residential & commercial projects; golden-file CI regression suite locked before public launch.
