#!/usr/bin/env node
// Creates the Sprint 7 milestone, labels, epic and one GitHub issue per audit finding.
// Idempotent: issues are matched by the "[ID]" title prefix; numbers are saved to docs/audit/manifest.json
// after every creation, so an interrupted run can simply be re-run.
// Usage: node scripts/audit/create-issues.mjs [--dry-run]
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { findings } from './findings.data.mjs';
import { packages } from './packages.data.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const manifestPath = resolve(root, 'docs/audit/manifest.json');
const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
const dry = process.argv.includes('--dry-run');
const REPO = 'Yousef-Hegazy/Reviteer';
const MILESTONE = process.env.AUDIT_MILESTONE ?? 'Sprint 7: Production Hardening & UX Overhaul';
const LABEL = manifest.label;
const gh = (args) => execFileSync('gh', args, { cwd: root, encoding: 'utf8' }).trim();
const save = () => writeFileSync(manifestPath, JSON.stringify(manifest, null, 2) + '\n');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const labels = [
  [LABEL, '5319e7', 'December 2026 production audit'],
  ['severity:critical', 'b60205', ''], ['severity:high', 'd93f0b', ''], ['severity:medium', 'fbca04', ''], ['severity:low', 'c2e0c6', ''],
  ['model:haiku', '0e8a16', 'Run on Claude Haiku 5.5'], ['model:sonnet', '1d76db', 'Run on Claude Sonnet 5.5'],
  ['blocked:external', '000000', 'Needs a human/external input (cert, credential, Figma, live Revit)'],
];

const area = (where) => {
  if (/Desktop\.UI/.test(where)) return 'area:ui';
  if (/RevitBridge/.test(where)) return 'area:revit';
  if (/GeometryEngine/.test(where)) return 'area:geometry';
  if (/Standards/.test(where)) return 'area:standards';
  if (/gateway|installer|scripts\/|tools\/|tests\/|DESIGN\.md/.test(where)) return 'area:infra';
  return 'area:core';
};

async function main() {
  const existingLabels = new Set(JSON.parse(gh(['label', 'list', '--limit', '200', '--json', 'name'])).map((l) => l.name));
  for (const [name, color, desc] of labels) {
    if (!existingLabels.has(name) && !dry) gh(['label', 'create', name, '--color', color, '--description', desc || name]);
  }

  const milestones = JSON.parse(gh(['api', `repos/${REPO}/milestones?state=all&per_page=100`]));
  if (!milestones.some((m) => m.title === MILESTONE) && !dry) {
    gh(['api', `repos/${REPO}/milestones`, '-f', `title=${MILESTONE}`, '-f',
      'description=Fixes for the December 2026 production audit (docs/audit/AUDIT.md).']);
  }

  const existing = new Map();
  for (const i of JSON.parse(gh(['issue', 'list', '--state', 'all', '--limit', '1000', '--label', LABEL, '--json', 'number,title']))) {
    const m = /^\[([A-Z]+-\d+)\]/.exec(i.title);
    if (m) existing.set(m[1], i.number);
  }

  // Epic
  if (process.env.AUDIT_EPIC_KEY && !manifest[process.env.AUDIT_EPIC_KEY]) { manifest.epic = undefined; }
  if (!manifest.epic) {
    const epicTitle = `[EPIC] ${MILESTONE} (audit 2026-12)`;
    const found = JSON.parse(gh(['issue', 'list', '--state', 'all', '--search', `"${epicTitle}" in:title`, '--json', 'number,title']))
      .find((i) => i.title === epicTitle);
    if (found) { manifest.epic = found.number; if (process.env.AUDIT_EPIC_KEY) manifest[process.env.AUDIT_EPIC_KEY] = found.number; }
    else if (!dry) {
      const url = gh(['issue', 'create', '--title', epicTitle, '--milestone', MILESTONE, '--label', 'type:epic', '--label', LABEL,
        '--body', 'Tracks every issue from the December 2026 audit.\n\n- Plain-language list: `docs/audit/AUDIT.md`\n- Fix prompts: `docs/audit/prompts/`\n- Redesign: `docs/audit/design/stitch-prompts.md` (DESIGN-01)\n- Run: `/reviteer-fix-orchestrator` (2 parallel subagents, closes issues one by one)\n\nGate 2: `scripts/verify-sprint.ps1` must pass before closing this epic and the milestone.']);
      manifest.epic = Number(url.split('/').pop());
      if (process.env.AUDIT_EPIC_KEY) manifest[process.env.AUDIT_EPIC_KEY] = manifest.epic;
    }
    save();
  }

  const pkg = new Map(packages.map((p) => [p.id, p]));
  let created = 0;
  for (const [id, severity, wp, title, where, plain, fix] of findings) {
    if (existing.has(id)) { manifest.issues[id] = existing.get(id); continue; }
    const p = pkg.get(wp);
    const model = p.model === 'manual' ? null : p.model;
    const body = [
      `Epic: #${manifest.epic}`,
      `Work package: ${wp} — ${p.title} (\`docs/audit/prompts/${wp}.md\`)`,
      `Depends on: ${p.deps.length ? p.deps.join(', ') : 'None'}`,
      'Do NOT Run Concurrently With: packages sharing Owned Paths (enforced by scripts/audit/next-ready.mjs)',
      `Owned Paths: ${p.paths.join(', ')}`,
      `Requirements: ${p.reqs}`,
      `Grep Command: rg -n "${p.reqs.split(', ').join('|')}" docs/`,
      p.designGate || wp === 'WP00' ? 'Design Gate: Stitch -> developer approval -> Figma Dev MCP link recorded in DESIGN.md before coding.' : 'Design Gate: none',
      '',
      '### Problem (plain terms)', plain, '',
      '### Where', where.split('; ').map((w) => `- \`${w}\``).join('\n'), '',
      '### Fix', fix, '',
      '### Acceptance criteria',
      '- The problem above can no longer be reproduced.',
      '- A regression test covers it where testable.',
      '- Targeted tests and Gate 1 (`scripts/hygiene-changed.ps1`) pass.',
      '',
      `Run on: ${model ? `Claude ${model === 'haiku' ? 'Haiku' : 'Sonnet'} 5.5` : 'developer'}. Severity: ${severity}.`,
    ].join('\n');
    const args = ['issue', 'create', '--title', `[${id}] ${title}`, '--milestone', MILESTONE, '--body', body,
      '--label', 'type:story', '--label', LABEL, '--label', `severity:${severity}`, '--label', area(where), '--label', 'gate:1'];
    if (model) args.push('--label', `model:${model}`);
    if (wp === 'WP00') args.push('--label', 'needs:figma-link', '--label', 'area:ui');
    if (dry) { console.log(`DRY ${id} ${area(where)} ${model ?? 'manual'}`); continue; }
    const url = gh(args);
    manifest.issues[id] = Number(url.split('/').pop());
    save();
    created += 1;
    await sleep(700); // stay under GitHub secondary rate limits
  }
  save();
  console.log(`epic=#${manifest.epic} created=${created} total=${Object.keys(manifest.issues).length}/${findings.length}`);
}

main().catch((e) => { console.error(e.message); process.exit(1); });
