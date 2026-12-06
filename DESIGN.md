# Design Registry (Stitch -> Figma Dev MCP)

> **Rules:**
> 1. Whenever the developer provides a Figma Dev MCP link to ANY agent (during implementation, design, or chat), the agent MUST add or update its row in the table below, swap the GitHub issue label from `needs:figma-link` to `design:approved` (if applicable via `gh issue edit`), and commit `DESIGN.md`.
> 2. Coding agents working on `area:ui` stories MUST look up the Figma link in `DESIGN.md` first—never ask the developer to re-paste a link that is already recorded.

## Screens & Components

| Issue | Screen / Component | Owned Slice | Status | Figma Dev MCP Link | Notes |
| --- | --- | --- | --- | --- | --- |
| UX performance fix | Grouped exceptions, viewport focus and Revit connection guidance | `UI/features/preflight-exceptions/`, `UI/features/project-import/`, `UI/features/viewport-3d/` | Approved | [Workspace review](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=20-4129&m=dev) | Light LTR reference; retain bilingual and theme support. |
| #22 | S1-05 / Minimal Photino React UX Slice — Drag-and-Drop DWG, Profile Picker, TanStack Query Pipeline & Live Progress | `UI/features/project-import/` | Approved | [Project Import](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=6-5&m=dev) | — |
| #24 | S2-01 / Web Worker Batched Float32Array Geometry Builder for CAD & Extruded 3D Walls/Openings | `UI/features/viewport-3d/workers/` | N/A (Worker) | — | Consumes 3D Viewport Material Tokens only |
| #25 | S2-02 / Unified R3F 2D Orthographic + 3D Perspective Viewport (frameloop=demand, 60 FPS, Layer Toggles) | `UI/features/viewport-3d/` | Approved | [English LTR](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=15-1547&m=dev), [Arabic RTL](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=15-2041&m=dev) | Developer prefers the bottom bar in the RTL design. |
| #27 | S2-04 / Interactive Amber Exception Drawer + Tier 1/2/3 Visual Remapping & Override Controls | `UI/features/preflight-exceptions/` | Approved | [Amber Exception Drawer](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=18-2724&m=dev) | Ignore outer shell; implement Sheet drawer + Tier 1/2/3 controls |
| #28 | S2-05 / Full Bilingual EN (LTR) & AR (RTL) Localization + Light/Dark Theme Polish Across Shell & Slices | `UI/shared/i18n/`, `UI/shared/theme/` | Approved | [Settings & Localization](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=19-3137&m=dev) | Ignore outer App Shell; implement Settings & Localization/Theme polish using tokens.css and logical properties |
| #33 | S3-05 / Standards Profile Manager & Human-in-the-Loop PDF Rule Confirmation UI Slice | `UI/features/standards-profiles/` | Approved | [Standards Profile Manager](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=23-2&m=dev), [PDF Rule Review Drawer](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=23-335&m=dev) | Use minimal rail + hairline editor (`23-2`) and right-side Sheet drawer (`23-335`); retain bilingual EN/AR & Light/Dark support. |
| #38 | S4-05 / Interactive Round-Trip QA & Compliance Report Viewer + PDF/HTML/JSON Export Slice | `UI/features/qa-reports/` | Approved | [English Light](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=25-432&m=dev), [Arabic Light](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=25-2&m=dev) | Frame IDs verified with the local Figma Dev MCP server. |
| #83 | S6-07 / Template picker and OCR-assisted standards review | `UI/features/standards-profiles/` | Approved | [Standards PDF review](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=28-301&m=dev), [Revit templates](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=28-384&m=dev) | English light references verified through local Figma MCP. |
| #84 | S6-08 / Simplified chat and Advanced mode handoff | `UI/features/`, `UI/shared/` | Approved | [Revit recovery](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=27-2&m=dev), [Clarification](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=27-36&m=dev), [Approval and Advanced handoff](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=27-93&m=dev), [Reopened-model QA](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=27-144&m=dev) | English light reference. All four nodes retrieved through local Figma Dev MCP. |
| DESIGN-01 (audit 2026-12) | Redesign S1–S12: chat-first Guided mode, calm shell, status popover, Advanced refresh (EN/AR, light/dark) | `UI/features/guided-conversion/`, `UI/features/health-shell/`, `UI/features/project-import/`, `UI/features/viewport-3d/` | Needs Figma link | — | Prompts in `docs/audit/design/stitch-prompts.md`; add one row per approved S-screen node. |

## Shared Design System & Tokens

| Token / Shell Scope | Status | Figma Dev MCP Link | Notes |
| --- | --- | --- | --- |
| Core Palette & Semantic Tokens (Light/Dark + Traffic-Light Status) | Approved (Wired in tokens.css) | — | Maps directly to src/shared/theme/tokens.css |
| Typography & RTL Scale (EN + Arabic) | Approved (Wired in tokens.css) | — | Logical spacing, numeric tabular figures for CAD/dimensions |
| App Shell & Navigation Chrome (No URL Router) | Approved | [App Shell](https://www.figma.com/design/OqF02Eg5sjADgewZK6sps6/Reviteer?node-id=2-2&m=dev) | useShellStore.activeView switcher + Sheet/Dialog/Tabs chrome |
| 3D Viewport Material & Selection Colors | Approved (Wired in tokens.css) | — | Shared by R3F canvas and S2-01 geometry worker |
