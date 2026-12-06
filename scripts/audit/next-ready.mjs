#!/usr/bin/env node
// Prints the next audit work packages that are safe to start, one compact line each,
// so the orchestrator never has to read the manifest, issues or prompts itself.
//
// Usage:
//   node scripts/audit/next-ready.mjs [--max 2] [--busy WP01,WP07]   -> ready packages
//   node scripts/audit/next-ready.mjs --status                         -> one-line progress summary
//   node scripts/audit/next-ready.mjs --issues WP05                    -> "<ITEM-ID> #<issue> open|closed" lines
//
// Issues labelled blocked:external count as parked (not open).
// A package is READY when: it is not manual, at least one of its issues is open, every
// dependency package has all issues closed, and its paths do not overlap a busy/picked package.
// Order: wave, worst severity, id. Output line: WPxx<TAB>model<TAB>prompt<TAB>openIssues<TAB>title

import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const manifest = JSON.parse(readFileSync(resolve(root, 'docs/audit/manifest.json'), 'utf8'));
const args = process.argv.slice(2);
const opt = (name, fallback) => {
  const i = args.indexOf(name);
  return i >= 0 && args[i + 1] ? args[i + 1] : fallback;
};

const raw = execFileSync('gh', ['issue', 'list', '--state', 'all', '--limit', '1000', '--label', manifest.label,
  '--json', 'number,state,labels'], { cwd: root, encoding: 'utf8' });
// An issue labelled blocked:external is parked (needs a human input) and does not hold its package open.
const openByNumber = new Map(JSON.parse(raw).map((i) => [i.number,
  i.state === 'OPEN' && !i.labels.some((l) => l.name === 'blocked:external')]));
const itemOpen = (id) => {
  const n = manifest.issues[id];
  if (!n) throw new Error(`No issue number for ${id}; run scripts/audit/create-issues.mjs first.`);
  return openByNumber.get(n) !== false; // unknown => treat as open
};
const pkgById = new Map(manifest.packages.map((p) => [p.id, p]));
const openItems = (p) => p.items.filter(itemOpen);
const pkgDone = (p) => openItems(p).length === 0;

if (args.includes('--issues')) {
  const p = pkgById.get(opt('--issues', ''));
  if (!p) { console.log('UNKNOWN_PACKAGE'); process.exit(1); }
  for (const id of p.items) console.log(`${id}\t#${manifest.issues[id]}\t${itemOpen(id) ? 'open' : 'closed'}`);
  process.exit(0);
}

if (args.includes('--status')) {
  const all = manifest.packages.flatMap((p) => p.items);
  const closed = all.filter((id) => !itemOpen(id)).length;
  const done = manifest.packages.filter(pkgDone).map((p) => p.id);
  console.log(`issues ${closed}/${all.length} closed · packages done: ${done.join(',') || 'none'}`);
  process.exit(0);
}

const max = Number(opt('--max', '2'));
const busy = new Set(opt('--busy', '').split(',').filter(Boolean));
const rank = { critical: 0, high: 1, medium: 2, low: 3 };
const norm = (p) => p.replace(/\\/g, '/').toLowerCase();
const overlaps = (a, b) => a.some((x) => b.some((y) => norm(x).startsWith(norm(y)) || norm(y).startsWith(norm(x))));

const candidates = manifest.packages
  .filter((p) => !p.manual && !busy.has(p.id) && !pkgDone(p))
  .filter((p) => p.deps.every((d) => pkgDone(pkgById.get(d))))
  .sort((a, b) => a.wave - b.wave || rank[a.severity] - rank[b.severity] || a.id.localeCompare(b.id));

let locked = manifest.packages.filter((p) => busy.has(p.id)).flatMap((p) => p.paths);
const picked = [];
for (const p of candidates) {
  if (picked.length >= max) break;
  if (overlaps(p.paths, locked)) continue;
  picked.push(p);
  locked = locked.concat(p.paths);
}

if (picked.length) {
  for (const p of picked) {
    console.log(`${p.id}\t${p.model}\t${p.prompt}\t${openItems(p).map((id) => `${id}#${manifest.issues[id]}`).join(',')}\t${p.title}`);
  }
} else {
  const remaining = manifest.packages.filter((p) => !pkgDone(p));
  if (remaining.length === 0) console.log('DONE');
  else {
    const design = pkgById.get('WP00');
    const waitingDesign = design && !pkgDone(design) ? ' (DESIGN-01 open: wave 3 UI packages wait for Figma links)' : '';
    console.log(`NONE_READY remaining=${remaining.map((p) => p.id).join(',')} busy=${[...busy].join(',') || 'none'}${waitingDesign}`);
  }
}
