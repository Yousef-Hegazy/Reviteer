#!/usr/bin/env node
// Generates the audit deliverables from scripts/audit/*.data.mjs:
//   docs/audit/AUDIT.md            plain-language list of every finding
//   docs/audit/prompts/WPxx.md     one fix prompt per work package
//   docs/audit/manifest.json       machine-readable queue (issue numbers preserved across runs)
// Usage: node scripts/audit/generate.mjs
import { readFileSync, writeFileSync, existsSync, mkdirSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { findings } from './findings.data.mjs';
import { packages } from './packages.data.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const out = (p) => resolve(root, p);
mkdirSync(out('docs/audit/prompts'), { recursive: true });

const manifestPath = out('docs/audit/manifest.json');
const previous = existsSync(manifestPath) ? JSON.parse(readFileSync(manifestPath, 'utf8')) : { issues: {} };
const issues = previous.issues ?? {};

const rows = findings.map(([id, severity, wp, title, where, plain, fix]) => ({ id, severity, wp, title, where, plain, fix }));
const byWp = (wp) => rows.filter((r) => r.wp === wp);
const sevRank = { critical: 0, high: 1, medium: 2, low: 3 };
const worst = (items) => items.map((i) => i.severity).sort((a, b) => sevRank[a] - sevRank[b])[0];
const issueRef = (id) => (issues[id] ? `#${issues[id]}` : '(issue pending)');

// ---------- manifest ----------
const manifest = {
  generated: new Date().toISOString().slice(0, 10),
  label: 'audit:2026-12',
  issues,
  packages: packages.map((p) => ({
    id: p.id, wave: p.wave, model: p.model, manual: Boolean(p.manual), designGate: Boolean(p.designGate),
    title: p.title, deps: p.deps, paths: p.paths, reqs: p.reqs, severity: worst(byWp(p.id)),
    prompt: `docs/audit/prompts/${p.id}.md`, items: byWp(p.id).map((r) => r.id),
  })),
};
writeFileSync(manifestPath, JSON.stringify(manifest, null, 2) + '\n');

// ---------- prompts ----------
for (const p of packages) {
  const items = byWp(p.id);
  const lines = [
    `# ${p.id} — ${p.title}`,
    '',
    `- **Run on:** ${p.model === 'manual' ? 'developer (not an agent)' : `Claude ${p.model === 'haiku' ? 'Haiku 5.5' : 'Sonnet 5.5'}`}`,
    `- **Requirements:** ${p.reqs}  ·  grep: \`rg -n "${p.reqs.split(', ').join('|')}" docs/01_*.md\` (matched lines only)`,
    `- **Owned paths:** ${p.paths.map((x) => `\`${x}\``).join(', ')}`,
    `- **Depends on:** ${p.deps.length ? p.deps.join(', ') : 'none'}${p.designGate ? '  ·  **Design gate:** implement the Figma nodes recorded for audit 2026-12 in `DESIGN.md` using the local Figma Dev MCP server; do not freestyle.' : ''}`,
    '',
    'Read `docs/audit/prompts/_preamble.md` first (rules, token discipline, report format).',
    '',
    '## Items (one GitHub issue each)',
    '',
  ];
  for (const r of items) {
    lines.push(
      `### ${r.id} · ${r.severity} · ${issueRef(r.id)} — ${r.title}`,
      `- **Where:** ${r.where}`,
      `- **Problem:** ${r.plain}`,
      `- **Fix:** ${r.fix}`,
      `- **Done when:** the problem above can no longer be reproduced, a regression test covers it where testable, and targeted tests + Gate 1 pass.`,
      '',
    );
  }
  writeFileSync(out(`docs/audit/prompts/${p.id}.md`), lines.join('\n'));
}

// ---------- AUDIT.md ----------
const count = (s) => rows.filter((r) => r.severity === s).length;
const doc = [
  '# Reviteer audit — December 2026',
  '',
  `${rows.length} problems found across the desktop UI, AI pipeline, Revit bridge, conversion engine, gateway, installer and toolchain.`,
  `Critical **${count('critical')}** · High **${count('high')}** · Medium **${count('medium')}** · Low **${count('low')}**.`,
  '',
  '## Why the AI "does not work"',
  '',
  '1. **The guided review marks itself out of date the moment it starts (AI-01).** The screen compares two different counters that never match, so you always see "Conversion inputs changed. Restart the guided review." and the AI is never asked anything.',
  '2. **When it does get asked, the answer is cut off (AI-03).** Managed AI replies are limited to 1,024 tokens, too short for a batch of questions, so the reply is rejected as "invalid conversion questions".',
  '3. **Drawings with many warnings crash the request before sending (AI-02).** More than 32 pieces of evidence makes the app throw.',
  '4. **The admin account can never chat (AI-05),** and Managed mode offers a model the server refuses (AI-06).',
  '5. **Even when questions worked, nothing happened afterwards (FLOW-01/02/04/06).** Your answers were recorded but never applied, the AI was only allowed to read (never propose a plan), it was never called again after the questions, and the leftover warnings dropped you into a recovery state the screen cannot show, so "Continue in Advanced" was the only way out. WP32–WP34 make answers change the conversion, add an AI plan/summary phase, and keep you in Guided with real next actions.',
  '',
  'Fix order: WP01 → WP02/WP03 → WP04/WP05 → WP07. After WP01–WP05 the guided review reaches real questions; after WP32–WP34 it carries through to an approved build without leaving Guided.',
  '',
  '## How the fixes are organised',
  '',
  '- Every problem below is its own GitHub issue (label `audit:2026-12`, milestone *Sprint 7: Production Hardening & UX Overhaul*).',
  '- Problems touching the same files are grouped into a **work package** (WP) with one fix prompt in `docs/audit/prompts/WPxx.md`. The orchestrator skill (`/reviteer-fix-orchestrator`) runs at most 2 packages in parallel and closes each issue individually.',
  '- Each package runs on **Haiku 5.5** (mechanical) or **Sonnet 5.5** (new logic, concurrency, UI design work).',
  '- Wave 3 UI packages wait for the redesign (**DESIGN-01**): Stitch → your approval → Figma → links in `DESIGN.md`. Prompts: `docs/audit/design/stitch-prompts.md`.',
  '',
  '## Run the fixes',
  '',
  '1. Design first (wave 3 only): follow `docs/audit/design/stitch-prompts.md`, then close DESIGN-01.',
  '2. Open Claude Code in the repo root, switch to Sonnet (`/model sonnet`), and type `/reviteer-fix-orchestrator`. Headless: `claude -p "/reviteer-fix-orchestrator" --model sonnet`.',
  '3. It runs waves 1–2 right away (no design needed), 2 packages at a time in isolated worktrees, verifies, merges and closes issues one by one. Stop any time; re-running resumes from GitHub state.',
  '4. Check progress: `node scripts/audit/next-ready.mjs --status`.',
  '',
  '## Work packages',
  '',
  '| WP | Wave | Model | Items | Title | Depends on |',
  '| --- | --- | --- | --- | --- | --- |',
  ...packages.map((p) => `| ${p.id} | ${p.wave} | ${p.model} | ${byWp(p.id).length} | ${p.title} | ${p.deps.join(', ') || '—'} |`),
  '',
  '## All problems, in plain terms',
  '',
];
for (const p of packages) {
  doc.push(`### ${p.id} — ${p.title}`, '', '| ID | Severity | Problem | What the fix does | Issue |', '| --- | --- | --- | --- | --- |');
  for (const r of byWp(p.id)) {
    const esc = (s) => s.replace(/\|/g, '\\|');
    doc.push(`| ${r.id} | ${r.severity} | **${esc(r.title)}.** ${esc(r.plain)} | ${esc(r.fix)} | ${issueRef(r.id)} |`);
  }
  doc.push('');
}
doc.push(
  '## Not a problem (by request)',
  '',
  '- The gateway admin account and its setup are intentional and kept as is. AI-05 makes the admin account *work*, it does not remove it.',
  '',
  '## Environment set up during the audit',
  '',
  '- ODA File Converter 27.10 installed (winget `ODA.ODAFileConverter`, freeware, never bundled) so the DWG fallback chain can be tested.',
  '- Token-saving tools installed for agents: `ripgrep` (`rg`, required by AGENTS.md grep commands and previously missing from PATH), `ast-grep`, `jq`, and `rtk` 1.3.0 (Apache-2.0 CLI that compresses build/test/git/gh output 60–90%).',
  '- Baseline at audit time: `dotnet build` 0 errors / 17 warnings; `dotnet test` passing; UI `tsc` + `eslint` clean; Vitest 172 passed / 4 timed out; `pnpm audit --prod` 1 critical, 2 high, 1 moderate.',
  '',
);
writeFileSync(out('docs/audit/AUDIT.md'), doc.join('\n'));
console.log(`findings=${rows.length} packages=${packages.length} issuesKnown=${Object.keys(issues).length}`);
