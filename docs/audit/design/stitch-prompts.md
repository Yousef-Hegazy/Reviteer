# Reviteer redesign: Stitch prompts → Figma → agents (DESIGN-01)

This is the developer-run design step that unblocks wave 3 (WP24–WP28). The pipeline follows the repo rule:
Stitch generates → you approve → export to Figma → paste Figma Dev MCP node links into `DESIGN.md` → label the DESIGN-01 issue `design:approved` and close it. The orchestrator then lets the UI packages run, and each agent implements the Figma nodes through the local Figma Dev MCP server.

## Design direction (what changes and why)

- **Guided mode = a real chat, the drawing beside it.** A conversation pane on the start side (≈440 px), and the main area to the end side. Before a drawing is added, the main area is one big friendly drop zone and the chat shows one greeting plus one button. After a drawing loads, the main area gets two tabs, **Model** (2D/3D preview) and **Review** (warnings, levels and decisions in plain language). The chat stays visible next to the tabs instead of becoming a tab, because the AI asks about specific geometry and the user must see the drawing while answering. Evidence chips in a message highlight that region in the Model tab.
- **Narrow windows (< 1100 px):** chat and main area become tabs **Chat · Model · Review**, with a badge on Chat when a question is waiting.
- **Zero setup up front.** Standards profile, Revit template, AI connection/model, chat language and output location get defaults and live behind one "Conversion settings" gear in the composer, shown as small chips ("Global AIA Metric · Starter template · Managed AI"). Sign-in, Revit-not-open and quota problems appear as an assistant message with one action button, never as disabled controls.
- **Questions feel like messaging.** An assistant bubble gives the question, a 1-line "why I'm asking", and 2–4 option chips. The recommended option has a clear "Recommended" tag and each option has a one-line consequence. One click answers (with Undo), and the answer appears as a user bubble. A small "Question 2 of 4" progress line.
- **Calm header.** Logo · Workspace / Standards / Reports · (right) Guided|Advanced segmented control · one status dot with popover (App, Revit, DWG converter, with fix actions) · account avatar (menu holds language, theme, plan, sign-out). Settings stays as a nav item.
- **Advanced mode keeps its power** but explains itself: disabled actions show the reason, warnings are grouped with counts and a "View all" drawer, and the viewport chrome is in-flow with no fake scale.

## Step 1: paste this design-system brief into Stitch first

```
Design system for "Reviteer", a Windows desktop app (1440×900 primary, must also work at 1024×700) that converts AutoCAD DWG/DXF drawings into Autodesk Revit models for architects. Audience: practicing architects and BIM coordinators, not developers. Tone: calm, precise, trustworthy, architectural. No marketing fluff, no gradients, no glassmorphism, no emoji.

Colors (light): background #FAF9F5, card #FFFFFF, foreground #1A1C1A, muted #F4F4F0, muted text #3F4849, primary deep teal #00454A (white text), accent #DCE1DD, border #BFC8C9. Status: green #286A48 on #E7F3EC, amber #875206 on #FBF1E1, red #A62F31 on #FCEAEA.
Colors (dark): background #151C1E, card #1B2427, foreground #F1F1ED, muted #212C2E, muted text #A4B0B0, primary #8CCAC4 (text #0C2426), accent #243B3D, border #334143. Status green #5EC28D, amber #F0B354.
Type: IBM Plex Sans (Latin) + IBM Plex Sans Arabic; IBM Plex Mono only for file names, coordinates and layer names. Minimum text size 12px; body 14px; section titles 16px semibold; page title 20px. Radius 8px. 4px spacing grid. Hairline 1px borders, very soft shadows only on popovers/sheets.
Components follow shadcn/ui anatomy (Button, Tabs, Sheet, Dialog, Popover, Select, Badge, Tooltip, ToggleGroup, ScrollArea, Alert). Icons: Lucide, 16px, stroke 1.75.
Must support English LTR and Arabic RTL (mirror layout using start/end, not left/right) and light/dark themes.
```

## Step 2: generate these screens (one Stitch prompt each, English light first)

**S1 · App shell, Guided, empty (first launch)**
```
Reviteer desktop window 1440×900, light theme, Guided mode, nothing loaded yet. Top bar 56px: left "R" teal logo tile + "Reviteer"; nav tabs Workspace (active), Standards, Reports, Settings; right side: a segmented control "Guided | Advanced" (Guided selected), a single round status dot (green) with tooltip "All systems ready", and a user avatar button. Below: two panes. Start pane 440px "Chat": an assistant message "Hi! Drop a DWG or DXF and I'll prepare it for Revit. I'll only ask about things I can't work out myself." with one primary button "Add drawing". At the bottom a composer: a paperclip button, a text field "Ask or add a note…", a Send button, and below the field a row of small muted chips "Global AIA · Metric", "Starter template", "Managed AI", plus a gear icon button "Conversion settings". Main pane: a large dashed drop zone centered, cube-and-sheet line illustration, title "Drop a drawing to start", subtitle "DWG or DXF · plans, sections and XREFs", secondary button "Browse files". No other controls. Generous whitespace.
```

**S2 · Guided, drawing checked, AI working**
```
Same shell. A drawing "Villa-Ground.dwg" is loaded. Main pane has tabs "Model" (active) and "Review". Model tab shows a clean 2D plan preview on a light grid with a slim in-flow toolbar at top: "2D | 3D" toggle, Fit, Layers, zoom − 100% +. A small floating legend chip bottom-start: "● 214 ready ● 6 to review". Chat pane transcript: user bubble "Villa-Ground.dwg" file chip (1.5 MB). Assistant step cards, compact, each one line with an icon and a "Details" link: "✓ Units: millimetres (verified)", "✓ 3 levels found: Ground 0.00, First +4.30, Annex +8.00", "! 72 warnings, 6 need you" with chip "Review". Then an assistant typing indicator "Reviewing your drawing…" with a subtle 3-dot animation and elapsed time 00:12, and a text button "Stop".
```

**S3 · Guided, clarification question (the key screen)**
```
Same shell, Model tab active, one wall region in the plan is highlighted with a teal outline and a small numbered pin "1". Chat transcript: earlier step cards collapsed into one line "Drawing checked · 3 levels · 72 warnings". Then an assistant question bubble: header "Question 2 of 4". Text: "Walls on layer A-WALL-EXT are 300 mm thick. Which Revit wall type should I use?" A muted line with an info icon: "Why I'm asking: no firm rule matches this thickness." An evidence chip "See in drawing ①". Below, three option chips stacked full-width, each with a title and one-line consequence: (1) "Exterior – Insulated 300" with a teal "Recommended" tag, "Matches your firm's insulated wall standard"; (2) "Generic – 300 mm", "Simple wall, no layers; edit later in Revit"; (3) "Skip these walls", "They won't be built". Under the chips: muted text "Pick one, or type your own answer below". Previous question shown above as an assistant bubble + a right-aligned user bubble "Ground floor at 0.00" with a small "Undo" link.
```

**S4 · Guided, plan approval and build**
```
Same shell. Chat transcript ends with an assistant "Ready to build" card: title "Ready to build in Revit 2027", a compact summary list with counts "142 walls · 38 doors · 24 windows · 3 floors · 11 rooms", a muted line "2 assumptions: ground floor at 0.00 (profile default), parapet 1.0 m", output row in mono "D:\\Projects\\Villa\\Villa-Ground.rvt" with "Change" link, and if the file exists an inline amber note "A file with this name exists" with segmented choice "Replace | Save as new". Primary button "Build in Revit", secondary text button "Continue in Advanced". Second variant below: the same card replaced by a live progress card "Building… Walls (3 of 7 passes)" with a thin progress bar, elapsed 01:24, "Cancel" text button. Third variant: success card "Model saved" with green check, file name, counts "Built 214 · Defaulted 6 · Skipped 0", buttons "Open in Revit" (primary) and "View report".
```

**S5 · Guided, blocked states as messages**
```
Same shell, show four assistant message variants stacked as a component sheet, each with one clear action and calm amber/neutral styling (no red unless failure): (a) "Revit 2027 isn't open. I need it to build." button "Open Revit"; (b) "Sign in to use Reviteer Managed AI (you have 18 of 20 reviews left this month)." button "Sign in", secondary "Use my own AI key"; (c) "This month's AI reviews are used up." buttons "Continue without AI" and "See plans"; (d) failure "The AI reply was incomplete. I kept your answers." buttons "Try again" and "Continue in Advanced", plus a small "Details" disclosure showing an error code in mono.
```

**S6 · Conversion settings popover**
```
Popover anchored to the composer gear, 360px wide, title "Conversion settings". Rows, each label + compact Select: "Standards profile" (Global AIA CAD Standard — Metric), "Revit template" (reviteer-starter-metric.rte, link "Import .rte"), "AI" (Reviteer Managed DeepSeek; helper "18 of 20 reviews left"), "Model" (DeepSeek Chat), "Chat language" (Same as app: English), "Save models to" (folder path in mono, "Change"). Footer muted note "Changing AI during a review restarts it." Close button.
```

**S7 · Status popover + account menu**
```
Two small overlays from the header. (a) Status popover 320px: rows with status dot + label + action: "Reviteer engine · Ready", "Revit 2027 · Not open" button "Open Revit", "DWG converter · ODA File Converter 27.10 installed" (or amber "Not installed" + button "Install (free)" + link "Why?"). (b) Account menu from avatar: name/email, plan badge "Pro", "18 of 20 AI reviews left" with thin meter, items: Language (English / العربية), Theme (Light / Dark / System), Settings, Sign out.
```

**S8 · Narrow window 1024×700**
```
Reviteer at 1024×700, Guided mode with a drawing loaded. The two panes collapse into top tabs "Chat (1)" "Model" "Review" under the header; Chat tab active with the question bubble from S3 and a sticky composer. Header condenses: nav becomes icon+label compact, segmented control stays.
```

**S9 · Review tab**
```
Main pane "Review" tab: plain-language summary. Section "Needs your decision (6)" as rows with icon, one-line description and "Fix" button. Section "Assumptions I made (2)". Section "Warnings (72)" grouped: "Unmapped layers · 41", "Small gaps healed · 18", "Text without room · 13", each expandable, with "View in model" links. Search field and filter chips All / Needs decision / Info.
```

**S10 · Advanced mode refresh**
```
Reviteer Advanced mode 1440×900. Start panel 360px with tabs Import / Layers / Audit. Import: drawing file card, standards profile select, template, coordination summary as ONE line "Units mm · aligned · 3 levels" with "Review details" link (no raw engine text). Sticky footer with "Validate" (secondary) and "Convert & Build" (primary); when disabled, a muted line above explains why, e.g. "Add a drawing to continue". Main area: viewport with in-flow top bar (level name, real scale or none, coordinates in mono, status chips "214 ready · 6 to review") and a compact bottom toolbar: 2D/3D toggle, Fit, a "View" dropdown (Grid, XREF, Labels), zoom. Layers tab lists only real layers from the drawing with toggle + count; empty state "Layers appear after you add a drawing".
```

**S11 · Arabic RTL variants**
```
Recreate S3 and S10 in Arabic (RTL): mirror the layout (chat pane on the right, toolbars mirrored), IBM Plex Sans Arabic, keep CAD layer names, file paths and numbers in LTR mono inside the RTL text. Question text: "الجدران في الطبقة A-WALL-EXT بسماكة 300 مم. أي نوع جدار في Revit تفضّل؟" Options: "خارجي – معزول 300" (موصى به), "عام – 300 مم", "تخطي هذه الجدران".
```

**S12 · Dark theme variants**
```
Recreate S2 and S3 in dark theme using the dark tokens; viewport background slightly darker than cards; highlights keep the teal family; maintain WCAG AA contrast.
```

## Step 3: approve, export, record

1. Iterate in Stitch until S1–S12 look right. Then export to Figma (Stitch → Figma export) into the existing Reviteer Figma file, one page "Audit 2026-12 Redesign".
2. In Figma Dev Mode, copy each frame's Dev MCP link (`…?node-id=…&m=dev`).
3. Add rows to `DESIGN.md` → *Screens & Components*: Issue `DESIGN-01 (#<n>)`, Screen = S1…S12 names, Owned Slice per the table below, Status `Approved`, the link, and notes.
4. `gh issue edit <DESIGN-01 #> --remove-label needs:figma-link --add-label design:approved` then close it. The orchestrator picks up WP24–WP28 automatically.

| Screen | Implemented by |
| --- | --- |
| S1, S7, S8 | WP24 (shell, status popover, account menu, responsive panes) |
| S1, S2, S4, S5, S6, S9 | WP25 (Guided chat workspace) |
| S3, S11 | WP26 (question cards, RTL) |
| S10 | WP28 (Advanced layout) |
| S12 | all UI packages (theme check) |

Tip: if you would rather have an agent drive Stitch, connect the Stitch MCP server and run: "Use the Stitch MCP to generate screens S1–S12 from docs/audit/design/stitch-prompts.md with the design-system brief first; save HTML/PNG exports to `.stitch/designs/audit-2026-12/`." Approval and the Figma export stay with you.
