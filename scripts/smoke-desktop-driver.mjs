import { spawn } from 'node:child_process';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

function parseArgs(argv) {
  const out = {};
  for (let i = 2; i < argv.length; i += 1) {
    const token = argv[i];
    if (!token?.startsWith('--')) continue;
    const key = token.slice(2);
    const next = argv[i + 1];
    if (next !== undefined && !next.startsWith('--')) {
      out[key] = next;
      i += 1;
    } else {
      out[key] = 'true';
    }
  }
  return out;
}

function getFreePort() {
  return new Promise((resolve, reject) => {
    const srv = net.createServer();
    srv.unref();
    srv.on('error', reject);
    srv.listen(0, '127.0.0.1', () => {
      const { port } = srv.address();
      srv.close(() => resolve(port));
    });
  });
}

async function waitForJson(url, timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(url);
      if (res.ok) return await res.json();
    } catch {
      // retry
    }
    await new Promise((r) => setTimeout(r, 150));
  }
  throw new Error(`Timed out waiting for CDP endpoint: ${url}`);
}

class CdpSession {
  constructor(ws) {
    this.ws = ws;
    this.seq = 0;
    this.pending = new Map();
    this.events = new Map();
    ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(String(ev.data));
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message || JSON.stringify(msg.error)));
        else resolve(msg.result);
      } else if (msg.method) {
        const listeners = this.events.get(msg.method) || [];
        for (const fn of listeners) fn(msg.params);
      }
    });
  }

  on(method, fn) {
    const arr = this.events.get(method) || [];
    arr.push(fn);
    this.events.set(method, arr);
  }

  send(method, params = {}) {
    const id = ++this.seq;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }

  async eval(expression) {
    const res = await this.send('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true,
    });
    if (res.exceptionDetails) {
      throw new Error(`JS error: ${JSON.stringify(res.exceptionDetails)}`);
    }
    return res.result?.value;
  }
}

async function waitFor(fn, label, timeoutMs = 60000, intervalMs = 250) {
  const deadline = Date.now() + timeoutMs;
  let lastVal;
  while (Date.now() < deadline) {
    lastVal = await fn();
    if (lastVal) return lastVal;
    await new Promise((r) => setTimeout(r, intervalMs));
  }
  throw new Error(`Timed out waiting for: ${label} (last=${JSON.stringify(lastVal)})`);
}

async function main() {
  const args = parseArgs(process.argv);
  const edgePath = args.edge || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
  const indexHtml = path.resolve(args.index);
  const hostExe = path.resolve(args.host);
  const cadFile = path.resolve(args.cad);
  const outputFile = path.resolve(args.output);
  const profileRoot = path.resolve(args.profiles);
  const templateRoot = path.resolve(args.templates);
  const revitClosed =
    args.revitClosed === '1' ||
    args.revitClosed === 'true' ||
    args['revit-closed'] === '1' ||
    args['revit-closed'] === 'true' ||
    process.env.REVITEER_SMOKE_REVIT_CLOSED === '1';
  const importRoot = path.dirname(cadFile);
  const outputRoot = path.dirname(outputFile);

  fs.mkdirSync(outputRoot, { recursive: true });
  if (fs.existsSync(outputFile)) {
    fs.unlinkSync(outputFile);
  }

  const userDataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'reviteer-edge-smoke-'));
  const port = await getFreePort();
  const ipcLogs = [];
  const hostMetrics = [];
  const previewResponses = [];
  const runtimeErrors = [];
  let lastStartId = null;
  let lastBuildResponse = null;
  let lastOpenResponse = null;

  const host = spawn(hostExe, [], {
    stdio: ['pipe', 'pipe', 'pipe'],
    env: {
      ...process.env,
      REVITEER_IMPORT_ROOT: importRoot,
      REVITEER_PROFILE_ROOT: profileRoot,
      REVITEER_TEMPLATE_ROOT: templateRoot,
      REVITEER_OUTPUT_ROOT: outputRoot,
      REVITEER_SMOKE_CAD_FILE: cadFile,
      REVITEER_SMOKE_OUTPUT_FILE: outputFile,
      REVITEER_SMOKE_REVIT_CLOSED: revitClosed ? '1' : '0',
      REVITEER_IPC_METRICS: '1',
    },
  });

  host.stderr.on('data', (chunk) => {
    const text = chunk.toString('utf8').trim();
    if (!text) return;
    for (const line of text.split(/\r?\n/)) {
      const m = /^\[ipc-metric\]\s+id=(\S+)\s+method=(\S+)\s+queueWaitMs=([\d.]+)\s+handlerMs=([\d.]+)\s+envelopeMs=([\d.]+)\s+payloadChars=(\d+)\s+envelopeChars=(\d+)/.exec(line);
      if (m) {
        hostMetrics.push({
          id: m[1],
          method: m[2],
          queueWaitMs: Number(m[3]),
          handlerMs: Number(m[4]),
          envelopeMs: Number(m[5]),
          payloadChars: Number(m[6]),
          envelopeChars: Number(m[7]),
        });
      } else {
        ipcLogs.push(`[host-stderr] ${line}`);
      }
    }
  });

  const edge = spawn(edgePath, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    '--allow-file-access-from-files',
    `--remote-debugging-port=${port}`,
    `--user-data-dir=${userDataDir}`,
    'about:blank',
  ], { stdio: 'ignore' });

  let ws;
  try {
    const targets = await waitForJson(`http://127.0.0.1:${port}/json/list`);
    const pageTarget = targets.find((t) => t.type === 'page') || targets[0];
    if (!pageTarget?.webSocketDebuggerUrl) {
      throw new Error('Could not find Edge CDP page target.');
    }

    ws = new WebSocket(pageTarget.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
      ws.addEventListener('open', resolve, { once: true });
      ws.addEventListener('error', reject, { once: true });
    });

    const cdp = new CdpSession(ws);
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await cdp.send('Runtime.addBinding', { name: '__reviteerSend' });

    const reqIdToMethod = new Map();
    cdp.on('Runtime.bindingCalled', (params) => {
      if (params.name === '__reviteerSend') {
        try {
          const parsed = JSON.parse(params.payload);
          reqIdToMethod.set(parsed.id, parsed.method);
        } catch {
          // ignore
        }
        host.stdin.write(`${params.payload}\n`);
      }
    });

    cdp.on('Runtime.exceptionThrown', (params) => {
      runtimeErrors.push(JSON.stringify(params.exceptionDetails));
    });

    let stdoutBuf = '';
    let revitStatusResult = null;
    host.stdout.on('data', (chunk) => {
      stdoutBuf += chunk.toString('utf8');
      let nl;
      while ((nl = stdoutBuf.indexOf('\n')) >= 0) {
        const line = stdoutBuf.slice(0, nl).trim();
        stdoutBuf = stdoutBuf.slice(nl + 1);
        if (!line) continue;
        try {
          const env = JSON.parse(line);
          const method = reqIdToMethod.get(env.id);
          if (method === 'revit.status' && env.ok && env.payloadJson) {
            revitStatusResult = JSON.parse(env.payloadJson);
          } else if (method === 'conversion.getPreview' && env.ok) {
            const parsedPreview = env.payloadJson && env.payloadJson !== 'null' ? JSON.parse(env.payloadJson) : null;
            previewResponses.push({
              id: env.id,
              ok: env.ok,
              payloadBytes: env.payloadJson ? Buffer.byteLength(env.payloadJson, 'utf8') : 0,
              envelopeBytes: Buffer.byteLength(line, 'utf8'),
              revision: parsedPreview?.revision ?? null,
              entityCount: parsedPreview?.rawCadGraph?.entities?.length ?? 0,
              blockCount: parsedPreview?.rawCadGraph?.blocks?.length ?? 0,
              layerCount: parsedPreview?.rawCadGraph?.layers?.length ?? 0,
            });
          } else if (method === 'conversion.start') {
            console.error('[smoke] conversion.start ->', JSON.stringify(env));
            if (env.ok && env.payloadJson) lastStartId = JSON.parse(env.payloadJson).id;
          } else if (method === 'conversion.poll' && env.ok && env.payloadJson) {
            const snap = JSON.parse(env.payloadJson);
            if (snap.progress?.length || snap.status !== 'running') {
              console.error('[smoke] conversion.poll ->', snap.status, JSON.stringify(snap.progress), snap.error || '');
            }
            if (snap.status !== 'running') {
              lastBuildResponse = snap;
            }
          } else if (method === 'files.openInRevit' && env.payloadJson) {
            lastOpenResponse = JSON.parse(env.payloadJson);
          }
          ipcLogs.push(`${method || env.id}: ok=${env.ok}${env.error ? ` err=${env.error}` : ''}`);
        } catch {
          // ignore
        }
        void cdp.eval(`window.__reviteerDeliver && window.__reviteerDeliver(${JSON.stringify(line)})`).catch(() => {});
      }
    });

    await cdp.send('Page.addScriptToEvaluateOnNewDocument', {
      source: `
        (() => {
          const listeners = [];
          window.__smokeTelemetry = { parses: [], workerPosts: [], workerDones: [] };
          const OrigWorker = window.Worker;
          window.Worker = class extends OrigWorker {
            constructor(url, opts) {
              super(url, opts);
              const createdAt = performance.now();
              this.addEventListener('message', (ev) => {
                window.__smokeTelemetry.workerDones.push({
                  id: ev.data?.id ?? null,
                  workerReadyMs: Math.round((performance.now() - createdAt) * 100) / 100,
                });
              });
            }
            postMessage(data, transfer) {
              window.__smokeTelemetry.workerPosts.push({
                id: data?.id ?? null,
                entities: data?.entities?.length ?? 0,
                blocks: data?.blocks?.length ?? 0,
                chunked: Array.isArray(data?.rawJsonChunks),
              });
              return super.postMessage(data, transfer);
            }
          };
          window.__reviteerDeliver = (msg) => {
            const t0 = performance.now();
            for (const fn of listeners) fn(msg);
            const t1 = performance.now();
            if (msg.includes('"rawCadGraph"') || msg.length > 50000) {
              window.__smokeTelemetry.parses.push({
                envelopeChars: msg.length,
                deliverAndParseMs: Math.round((t1 - t0) * 100) / 100,
              });
            }
          };
          window.external = {
            sendMessage: (msg) => window.__reviteerSend(msg),
            receiveMessage: (cb) => listeners.push(cb),
          };
        })();
      `,
    });

    await cdp.send('Page.navigate', { url: pathToFileURL(indexHtml).href });

    await waitFor(
      () => cdp.eval(`document.body && document.body.innerText.includes('Host Ready')`),
      'Host Ready status in shipped UI',
      30000,
    );

    await waitFor(
      () => Promise.resolve(revitStatusResult),
      'revit.status IPC response',
      30000,
    );

    if (revitClosed) {
      if (revitStatusResult.connected) {
        throw new Error(`Expected Revit closed status in --revitClosed mode, got: ${JSON.stringify(revitStatusResult)}`);
      }
    } else {
      if (!revitStatusResult.connected) {
        throw new Error(`Revit 2027 add-in is not connected (${JSON.stringify(revitStatusResult)}). IPC logs: ${ipcLogs.join(' | ')}`);
      }

      await waitFor(
        () => cdp.eval(`document.body.innerText.includes('Revit 2027 Connected')`),
        'Revit 2027 Connected badge in UI',
        15000,
      );
    }

    await waitFor(
      () => cdp.eval(`document.body.innerText.includes('Metric residential') && document.body.innerText.includes('reviteer-starter-metric.rte')`),
      'Shipped profile & template loaded in UI',
      15000,
    );

    await waitFor(
      () => cdp.eval(`Boolean(document.querySelector('[data-viewport-state="empty"]'))`),
      'Initial empty viewport state before CAD import',
      10000,
    );

    // 1. Import CAD via shipped Browse button -> SmokePicker returns Drawing-.dwg
    await cdp.eval(`(() => {
      const btns = Array.from(document.querySelectorAll('button'));
      const browse = btns.find(b => b.textContent && b.textContent.trim() === 'Browse');
      if (!browse) throw new Error('Browse button not found');
      browse.click();
      return true;
    })()`);

    await waitFor(
      () => cdp.eval(`document.body.innerText.includes('Drawing-.dwg')`),
      'Drawing-.dwg queued in UI',
      15000,
    );

    // Verify auto-resolved output path preserved Drawing-.rvt, then switch to isolated smoke output path via Change button
    const autoOutputInfo = await cdp.eval(`(() => {
      const span = Array.from(document.querySelectorAll('span')).find(s => s.textContent && s.textContent.startsWith('Output:'));
      const preserved = Array.from(document.querySelectorAll('p')).find(p => p.textContent && p.textContent.includes('preserved'));
      return { outputText: span?.textContent || '', preservedText: preserved?.textContent || '' };
    })()`);
    if (!/_reviteer(?:_\d+)?\.rvt/i.test(autoOutputInfo.outputText) || !autoOutputInfo.preservedText.includes('Drawing-.rvt')) {
      throw new Error(`Expected non-colliding auto-renamed output path preserving Drawing-.rvt, got: ${JSON.stringify(autoOutputInfo)}`);
    }

    await cdp.eval(`(() => {
      const btn = Array.from(document.querySelectorAll('button')).find(b => b.textContent && b.textContent.trim() === 'Change');
      if (!btn) throw new Error('Change output button not found');
      btn.click();
      return true;
    })()`);

    const outputBaseName = path.basename(outputFile);
    await waitFor(
      () => cdp.eval(`document.body.innerText.includes(${JSON.stringify(outputBaseName)})`),
      'Separate smoke output path active in UI',
      10000,
    );

    // 2. Validate & Review
    await cdp.eval(`(() => {
      const btn = Array.from(document.querySelectorAll('button')).find(b => b.textContent && b.textContent.trim() === 'Validate');
      if (!btn) throw new Error('Validate button not found');
      btn.click();
      return true;
    })()`);

    await waitFor(
      () => cdp.eval(`document.body.innerText.includes('Validation complete')`),
      'Validation complete status',
      60000,
    );

    await waitFor(
      () => cdp.eval(`(() => {
        const vp = document.querySelector('[data-viewport-state="ready"]');
        const canvas = document.querySelector('canvas');
        if (!vp || !canvas) return null;
        const rect = canvas.getBoundingClientRect();
        if (rect.width <= 0 || rect.height <= 0) return null;
        if (vp.innerText.includes('Sample preview')) return null;
        return { width: rect.width, height: rect.height };
      })()`),
      'Production canvas ready state after validation',
      30000,
    );

    // Assert actual canvas became ready through the production conversion.getPreview query (no fixture fallback)
    const canvasAudit = await cdp.eval(`(() => {
      const container = document.querySelector('[data-viewport-state="ready"]');
      const canvas = container?.querySelector('canvas');
      const rect = canvas ? canvas.getBoundingClientRect() : null;
      const headerText = container?.innerText || '';
      return {
        hasReady: Boolean(container),
        canvasWidth: rect?.width ?? 0,
        canvasHeight: rect?.height ?? 0,
        hasSampleFallbackText: headerText.includes('Sample preview'),
        hasLevelText: headerText.includes('Level 1'),
        telemetry: window.__smokeTelemetry,
      };
    })()`);
    const prodPreview = previewResponses.filter((p) => p.entityCount > 0).at(-1);
    const prodPreviewHostMetric = prodPreview
      ? hostMetrics.find((m) => m.id === prodPreview.id)
      : hostMetrics.filter((m) => m.method === 'conversion.getPreview' && m.payloadChars > 100).at(-1);

    if (
      !prodPreview ||
      prodPreview.revision === null ||
      prodPreview.revision < 1 ||
      prodPreview.blockCount > 16 ||
      !canvasAudit.hasReady ||
      canvasAudit.canvasWidth <= 0 ||
      canvasAudit.canvasHeight <= 0 ||
      canvasAudit.hasSampleFallbackText ||
      !canvasAudit.hasLevelText ||
      !canvasAudit.telemetry?.workerDones?.length
    ) {
      throw new Error(`Production preview canvas verification failed: prodPreview=${JSON.stringify(prodPreview)}, canvasAudit=${JSON.stringify(canvasAudit)}`);
    }

    const lastParse = canvasAudit.telemetry?.parses?.at(-1);
    const lastWorkerDone = canvasAudit.telemetry?.workerDones?.at(-1);
    const previewBreakdown = {
      queueWaitMs: prodPreviewHostMetric?.queueWaitMs ?? null,
      hostSerializeMs: prodPreviewHostMetric
        ? Math.round((prodPreviewHostMetric.handlerMs + prodPreviewHostMetric.envelopeMs) * 100) / 100
        : null,
      payloadBytes: prodPreview.payloadBytes,
      envelopeBytes: prodPreview.envelopeBytes,
      deliverAndParseMs: lastParse?.deliverAndParseMs ?? null,
      workerReadyMs: lastWorkerDone?.workerReadyMs ?? null,
      entities: prodPreview.entityCount,
      blocks: prodPreview.blockCount,
      layers: prodPreview.layerCount,
      revision: prodPreview.revision,
    };
    console.error('[smoke] production preview metrics:', JSON.stringify(previewBreakdown));

    if (revitClosed) {
      const viewport3dOk = await cdp.eval(`(() => {
        const btn = Array.from(document.querySelectorAll('button')).find(b => b.textContent && b.textContent.trim() === '3D BIM');
        if (!btn) return false;
        btn.click();
        const canvas = document.querySelector('canvas');
        const rect = canvas ? canvas.getBoundingClientRect() : null;
        return Boolean(rect && rect.width > 0 && rect.height > 0 && document.querySelector('[data-viewport-state="ready"]'));
      })()`);
      if (!viewport3dOk) {
        throw new Error('UI 3D BIM viewport did not remain in ready state with canvas (Revit closed).');
      }
      if (runtimeErrors.length > 0) {
        throw new Error(`Uncaught runtime JS errors in shipped UI: ${runtimeErrors.join('; ')}`);
      }
      console.log(JSON.stringify({
        status: 'PASS',
        mode: 'revit-closed',
        autoOutputInfo,
        previewMetrics: previewBreakdown,
        ipcCalls: ipcLogs.length,
      }, null, 2));
      return;
    }

    // Open Pre-Flight Exceptions drawer and inspect review UI
    await cdp.eval(`(() => {
      const summary = document.querySelector('[aria-label="Pre-flight summary"]');
      const btn = summary
        ? summary.querySelector('button')
        : Array.from(document.querySelectorAll('button')).find(b => b.textContent && /^\\d+\\s+(Ready|Exceptions|Amber)/.test(b.textContent.trim()));
      if (!btn) throw new Error('Preflight trigger button not found');
      btn.click();
      return true;
    })()`);

    await waitFor(
      () => cdp.eval(`Array.from(document.querySelectorAll('[role="dialog"]')).some(d => d.innerText.includes('Pre-Flight Exceptions'))`),
      'Pre-Flight Exceptions drawer open',
      10000,
    );

    const findDrawerExpr = `Array.from(document.querySelectorAll('[role="dialog"]')).find(d => d.innerText.includes('Pre-Flight Exceptions'))`;

    // Review: apply suggested mappings (and ignore non-building layers if offered) so Drawing-.dwg has buildable geometry
    const reviewInfo = await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const suggestBtn = Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept Suggested Mappings'));
      const ignoreBtn = Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('non-building layers from Revit'));
      return {
        hasSuggest: Boolean(suggestBtn && !suggestBtn.disabled),
        hasIgnore: Boolean(ignoreBtn && !ignoreBtn.disabled),
        dialogText: dlg.innerText,
      };
    })()`);
    console.error('[smoke] review initial:', JSON.stringify({ hasSuggest: reviewInfo.hasSuggest, hasIgnore: reviewInfo.hasIgnore }));

    if (reviewInfo.hasSuggest) {
      await cdp.eval(`(() => {
        const dlg = ${findDrawerExpr};
        const suggestBtn = Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept Suggested Mappings'));
        suggestBtn.click();
        return true;
      })()`);
      await waitFor(
        () => cdp.eval(`(() => {
          const dlg = ${findDrawerExpr};
          return Boolean(dlg && !dlg.innerText.includes('0 Ready') && (dlg.innerText.includes('Walls') || dlg.innerText.includes('Columns') || dlg.innerText.includes('Floors')));
        })()`),
        'Suggested mappings applied in review drawer',
        60000,
      );
    }

    // Exercise multi-region UI flow: Focus (separate from inclusion) -> isolate Region 1 -> restore Region 2 & 3 -> leave Region 4 excluded
    await waitFor(
      () => cdp.eval(`(() => {
        const dlg = ${findDrawerExpr};
        return Boolean(dlg && dlg.querySelector('[data-testid="region-row-region-1"]') && dlg.querySelector('[data-testid="region-row-region-4"]'));
      })()`),
      '4 regions rendered in review drawer',
      15000,
    );

    const includedBeforeIsolate = await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      return dlg?.querySelector('[data-testid="build-included-count"]')?.textContent || '';
    })()`);

    // Test Focus/Zoom button on Region 2 does NOT change export inclusion
    await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const row2 = dlg.querySelector('[data-testid="region-row-region-2"]');
      const focusBtn = Array.from(row2.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Focus'));
      if (!focusBtn) throw new Error('Focus button not found on Region 2');
      focusBtn.click();
      return true;
    })()`);
    const scopeAfterFocus = await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const row2 = dlg.querySelector('[data-testid="region-row-region-2"]');
      return {
        included: dlg?.querySelector('[data-testid="build-included-count"]')?.textContent || '',
        scopeSummary: dlg?.querySelector('[data-testid="region-export-scope-summary"]')?.textContent || '',
        hasFocusedBadge: Boolean(row2 && row2.innerText.includes('Focused')),
      };
    })()`);
    if (!scopeAfterFocus.hasFocusedBadge || scopeAfterFocus.included !== includedBeforeIsolate || !scopeAfterFocus.scopeSummary.includes('4 / 4 regions included')) {
      throw new Error(`Focus changed export inclusion unexpectedly: before=${includedBeforeIsolate}, after=${JSON.stringify(scopeAfterFocus)}`);
    }

    // Isolate Region 1 -> 143 walls
    await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const row1 = dlg.querySelector('[data-testid="region-row-region-1"]');
      const keepBtn = Array.from(row1.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Keep Only This'));
      if (!keepBtn) throw new Error('Keep Only This button not found on Region 1');
      keepBtn.click();
      return true;
    })()`);
    await waitFor(
      () => cdp.eval(`(() => {
        const dlg = ${findDrawerExpr};
        const acceptBtn = dlg && Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept & Build in Revit'));
        return Boolean(dlg && dlg.innerText.includes('Selected plan: Region 1') && dlg.innerText.includes('143 Walls') && acceptBtn && !acceptBtn.disabled);
      })()`),
      'Region 1 isolated (143 Walls)',
      60000,
    );

    // Restore Region 2 -> 143 + 89 = 232 walls
    await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const row2 = dlg.querySelector('[data-testid="region-row-region-2"]');
      const restoreBtn = Array.from(row2.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Restore'));
      if (!restoreBtn) throw new Error('Restore button not found on Region 2');
      restoreBtn.click();
      return true;
    })()`);
    await waitFor(
      () => cdp.eval(`(() => {
        const dlg = ${findDrawerExpr};
        const acceptBtn = dlg && Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept & Build in Revit'));
        return Boolean(dlg && dlg.innerText.includes('232 Walls') && acceptBtn && !acceptBtn.disabled);
      })()`),
      'Region 2 restored (232 Walls)',
      60000,
    );

    // Restore Region 3, leave Region 4 excluded -> 143 + 89 + 40 = 272 walls
    await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const row3 = dlg.querySelector('[data-testid="region-row-region-3"]');
      const restoreBtn = Array.from(row3.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Restore'));
      if (!restoreBtn) throw new Error('Restore button not found on Region 3');
      restoreBtn.click();
      return true;
    })()`);
    await waitFor(
      () => cdp.eval(`(() => {
        const dlg = ${findDrawerExpr};
        const acceptBtn = dlg && Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept & Build in Revit'));
        return Boolean(dlg && dlg.innerText.includes('272 Walls') && dlg.innerText.includes('3 / 4 regions included') && dlg.innerText.includes('Excluded: Regions 4') && acceptBtn && !acceptBtn.disabled);
      })()`),
      'Region 3 restored and Region 4 left excluded (272 Walls)',
      60000,
    );

    const exportScopeUi = await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const rowTexts = [1, 2, 3, 4].map((n) => ({
        id: 'region-' + n,
        text: dlg?.querySelector('[data-testid="region-row-region-' + n + '"]')?.innerText || '',
      }));
      return {
        scopeSummary: dlg?.querySelector('[data-testid="region-export-scope-summary"]')?.textContent || '',
        includedBadge: dlg?.querySelector('[data-testid="build-included-count"]')?.textContent || '',
        rowTexts,
        hasExcludedNotice: Boolean(dlg && dlg.innerText.includes('Excluded: Regions 4')),
      };
    })()`);
    const previewRegionBreakdown = await cdp.eval(`(async () => {
      const invoke = (method) => new Promise((resolve, reject) => {
        const reqId = 'smoke-check-' + Math.random().toString(36).slice(2);
        const timer = setTimeout(() => reject(new Error(method + ' timed out')), 10000);
        const origDeliver = window.__reviteerDeliver;
        window.__reviteerDeliver = (raw) => {
          origDeliver(raw);
          try {
            const env = JSON.parse(raw);
            if (env.id === reqId) {
              clearTimeout(timer);
              window.__reviteerDeliver = origDeliver;
              resolve(env.ok ? JSON.parse(env.payloadJson) : null);
            }
          } catch {}
        };
        window.external.sendMessage(JSON.stringify({ id: reqId, method }));
      });
      const diag = await invoke('preflight.getDiagnostics');
      const preview = await invoke('conversion.getPreview');
      const walls = preview?.semanticModel?.walls || [];
      const regions = diag?.regions || [];
      const counts = regions.map((r) => {
        const b = r.boundsMm;
        return {
          id: r.id,
          boundsMm: b,
          status: r.status,
          activeCount: r.activeCount,
          elementCount: r.elementCount,
          wallCandidates: walls.filter((w) => w.start.x >= b.minX - 1 && w.start.x <= b.maxX + 1 && w.start.y >= b.minY - 1 && w.start.y <= b.maxY + 1).length,
          wallIds: walls.filter((w) => w.start.x >= b.minX - 1 && w.start.x <= b.maxX + 1 && w.start.y >= b.minY - 1 && w.start.y <= b.maxY + 1).map((w) => w.id),
        };
      });
      return { totalWalls: walls.length, counts };
    })()`);
    console.error('[smoke] pre-Revit region breakdown:', JSON.stringify(previewRegionBreakdown.counts.map(({ wallIds: _w, ...rest }) => rest)));
    const expectedActiveElements = previewRegionBreakdown.counts.slice(0, 3).reduce((sum, r) => sum + r.activeCount, 0);
    const expectedTotalElements = previewRegionBreakdown.counts.reduce((sum, r) => sum + r.elementCount, 0);
    if (
      !exportScopeUi.scopeSummary.includes('3 / 4 regions included') ||
      !exportScopeUi.scopeSummary.includes(`${expectedActiveElements} / ${expectedTotalElements}`) ||
      exportScopeUi.includedBadge.trim() !== `${expectedActiveElements} / ${expectedTotalElements} included` ||
      !exportScopeUi.hasExcludedNotice ||
      exportScopeUi.rowTexts.slice(0, 3).some((r) => !r.text.includes('Included') || r.text.includes('Excluded')) ||
      !exportScopeUi.rowTexts[3].text.includes('Excluded') ||
      !exportScopeUi.rowTexts[3].text.includes(`0 / ${previewRegionBreakdown.counts[3]?.elementCount} active`)
    ) {
      throw new Error(`Unexpected UI export scope state: ui=${JSON.stringify(exportScopeUi)}, counts=${JSON.stringify(previewRegionBreakdown.counts.map(({ wallIds: _w, ...rest }) => rest))}`);
    }
    if (
      previewRegionBreakdown.totalWalls !== 272 ||
      previewRegionBreakdown.counts[0]?.wallCandidates !== 143 ||
      previewRegionBreakdown.counts[1]?.wallCandidates !== 89 ||
      previewRegionBreakdown.counts[2]?.wallCandidates !== 40 ||
      previewRegionBreakdown.counts[3]?.wallCandidates !== 0 ||
      previewRegionBreakdown.counts[3]?.status !== 'excluded'
    ) {
      throw new Error(`Unexpected pre-Revit wall counts across regions: ${JSON.stringify(previewRegionBreakdown)}`);
    }

    const postReviewText = await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      return dlg ? dlg.innerText.slice(0, 500) : '';
    })()`);
    console.error('[smoke] post-review drawer:', postReviewText);

    // 3. Build in Revit via UI
    await cdp.eval(`(() => {
      const dlg = ${findDrawerExpr};
      const acceptBtn = Array.from(dlg.querySelectorAll('button')).find(b => b.textContent && b.textContent.includes('Accept & Build in Revit'));
      if (!acceptBtn || acceptBtn.disabled) {
        throw new Error('Accept & Build in Revit button unavailable. Dialog: ' + dlg.innerText);
      }
      acceptBtn.click();
      return true;
    })()`);

    await waitFor(
      async () => {
        if (lastStartId) return true;
        const alertText = await cdp.eval(`(() => {
          const dlg = ${findDrawerExpr};
          const alert = dlg && dlg.querySelector('[role="alert"]');
          return alert ? alert.innerText : '';
        })()`);
        if (alertText && alertText.includes('Map at least one CAD layer')) {
          throw new Error(`Accept & Build blocked in review drawer: ${alertText}`);
        }
        return false;
      },
      'conversion.start IPC dispatch',
      15000,
    );

    await waitFor(
      async () => {
        if (lastBuildResponse) {
          if (lastBuildResponse.status === 'failed' || lastBuildResponse.status === 'unknown' || lastBuildResponse.status === 'cancelled') {
            throw new Error(`Build reached terminal non-success state: ${JSON.stringify(lastBuildResponse)}`);
          }
        }
        return cdp.eval(`document.body.innerText.includes('Revit build succeeded') || document.body.innerText.includes('Revit build completed with skipped elements')`);
      },
      'Revit build completion in UI',
      180000,
    );

    if (!fs.existsSync(outputFile) || fs.statSync(outputFile).size === 0) {
      throw new Error(`Expected built RVT at ${outputFile}`);
    }

    // Verify Revit build created wall geometry across ALL THREE included regions (not merely that an RVT exists)
    const buildSummary = lastBuildResponse?.result?.build;
    const buildPasses = buildSummary?.passes ?? [];
    const buildWarnings = buildSummary?.warnings ?? [];
    const levelsPass = buildPasses.find((p) => p.passName === 'Levels');
    const wallsPass = buildPasses.find((p) => p.passName === 'Walls');
    const skippedWallIds = new Set();
    for (const w of buildWarnings) {
      for (const match of w.matchAll(/\b(wall-\d+)\b/gi)) {
        skippedWallIds.add(match[1].toLowerCase());
      }
    }
    const createdByRegion = previewRegionBreakdown.counts.slice(0, 3).map((region) => ({
      id: region.id,
      planned: region.wallCandidates,
      created: region.wallIds.filter((id) => !skippedWallIds.has(id.toLowerCase())).length,
    }));
    const hasAnySkipped = buildPasses.some((p) => p.skippedCount > 0);
    const expectedOutcome = hasAnySkipped ? 'Partial' : 'Usable';
    if (
      !buildSummary?.succeeded ||
      buildSummary.outcome !== expectedOutcome ||
      !levelsPass ||
      levelsPass.createdCount < 1 ||
      !wallsPass ||
      wallsPass.plannedCount !== 272 ||
      wallsPass.createdCount === 0 ||
      wallsPass.createdCount + wallsPass.skippedCount !== wallsPass.plannedCount ||
      createdByRegion.some((r) => r.created === 0)
    ) {
      throw new Error(`Unexpected Revit build counts/outcome: outcome=${buildSummary?.outcome}, levelsPass=${JSON.stringify(levelsPass)}, wallsPass=${JSON.stringify(wallsPass)}, createdByRegion=${JSON.stringify(createdByRegion)}`);
    }

    // Verify created/skipped counts rendered in Build Summary by Category match buildPasses
    const categorySummary = await cdp.eval(`(() => {
      const heading = Array.from(document.querySelectorAll('p')).find(p => p.textContent && p.textContent.includes('Build Summary by Category'));
      return heading ? heading.parentElement.innerText : '';
    })()`);
    if (!categorySummary) {
      throw new Error('Build Summary by Category not rendered in UI.');
    }
    const activePasses = buildPasses.filter((p) => p.plannedCount > 0 || p.createdCount > 0 || p.skippedCount > 0);
    for (const pass of activePasses) {
      const expectedRatio = `${pass.createdCount}/${pass.plannedCount}`;
      if (!categorySummary.includes(pass.passName) || !categorySummary.includes(expectedRatio)) {
        throw new Error(`Build Summary by Category missing pass ${pass.passName} (${expectedRatio}): ${categorySummary}`);
      }
      if (pass.skippedCount > 0 && !categorySummary.includes(`${pass.skippedCount} skipped`)) {
        throw new Error(`Build Summary by Category missing skipped count for ${pass.passName}: ${categorySummary}`);
      }
    }

    // Verify terminal outcome retention across repeated conversion.poll calls via host IPC
    if (!lastStartId) {
      throw new Error('Missing conversion job id from conversion.start.');
    }
    const repeatPollOk = await cdp.eval(`(async () => {
      const reqId = 'smoke-repeat-' + Date.now();
      return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('Repeat poll timed out')), 5000);
        const origDeliver = window.__reviteerDeliver;
        window.__reviteerDeliver = (raw) => {
          origDeliver(raw);
          try {
            const env = JSON.parse(raw);
            if (env.id === reqId) {
              clearTimeout(timer);
              window.__reviteerDeliver = origDeliver;
              resolve(env);
            }
          } catch {}
        };
        window.external.sendMessage(JSON.stringify({ id: reqId, method: 'conversion.poll', payloadJson: JSON.stringify({ id: ${JSON.stringify(lastStartId)} }) }));
      });
    })()`);
    const repeatSnap = repeatPollOk?.ok && repeatPollOk?.payloadJson ? JSON.parse(repeatPollOk.payloadJson) : null;
    if (!repeatSnap || repeatSnap.status !== 'completed') {
      throw new Error(`Repeated poll did not retain terminal outcome: ${JSON.stringify(repeatPollOk)}`);
    }

    // 4. Reopen in 3D via Open in Revit button
    await cdp.eval(`(() => {
      const btn = Array.from(document.querySelectorAll('button')).find(b => b.textContent && b.textContent.trim() === 'Open in Revit');
      if (!btn) throw new Error('Open in Revit button not found');
      btn.click();
      return true;
    })()`);

    await waitFor(
      () => Promise.resolve(lastOpenResponse && lastOpenResponse.opened),
      'Open in Revit response',
      30000,
    );

    if (!lastOpenResponse.is3DView || !lastOpenResponse.activeViewName) {
      throw new Error(`Expected reopened Revit document to activate a 3D view, got: ${JSON.stringify(lastOpenResponse)}`);
    }
    if (typeof lastOpenResponse.visibleWallCount !== 'number' || lastOpenResponse.visibleWallCount <= 0) {
      throw new Error(`Expected reopened 3D view to contain visible walls, got: ${JSON.stringify(lastOpenResponse)}`);
    }
    if (lastOpenResponse.visibleWallCount !== wallsPass.createdCount) {
      throw new Error(`Reopened 3D view wall count (${lastOpenResponse.visibleWallCount}) did not match built wall count (${wallsPass.createdCount})`);
    }
    if (!lastOpenResponse.visibleBoundsMm) {
      throw new Error(`Expected reopened 3D view bounds across selected regions, got: ${JSON.stringify(lastOpenResponse)}`);
    }
    const vb = lastOpenResponse.visibleBoundsMm;
    const selectedRegions = previewRegionBreakdown.counts.slice(0, 3);
    const boundsPadMm = 500;
    for (const region of selectedRegions) {
      const rb = region.boundsMm;
      const overlaps =
        vb.maxX >= rb.minX - boundsPadMm &&
        vb.minX <= rb.maxX + boundsPadMm &&
        vb.maxY >= rb.minY - boundsPadMm &&
        vb.minY <= rb.maxY + boundsPadMm;
      if (!overlaps) {
        throw new Error(`Reopened 3D view bounds ${JSON.stringify(vb)} do not span selected ${region.id} (${JSON.stringify(rb)})`);
      }
    }
    const excludedBounds = previewRegionBreakdown.counts[3].boundsMm;
    if (vb.minX <= excludedBounds.maxX && vb.maxX >= excludedBounds.minX && vb.minY <= excludedBounds.maxY && vb.maxY >= excludedBounds.minY) {
      // Only fail if excluded region is disjoint from the convex bounding box of selected regions 1..3
      const selMinX = Math.min(...selectedRegions.map((r) => r.boundsMm.minX));
      const selMaxX = Math.max(...selectedRegions.map((r) => r.boundsMm.maxX));
      const selMinY = Math.min(...selectedRegions.map((r) => r.boundsMm.minY));
      const selMaxY = Math.max(...selectedRegions.map((r) => r.boundsMm.maxY));
      const excludedInsideSelectedSpan =
        excludedBounds.maxX >= selMinX && excludedBounds.minX <= selMaxX &&
        excludedBounds.maxY >= selMinY && excludedBounds.minY <= selMaxY;
      if (!excludedInsideSelectedSpan) {
        throw new Error(`Reopened 3D view bounds ${JSON.stringify(vb)} unexpectedly extend into excluded Region 4 (${JSON.stringify(excludedBounds)})`);
      }
    }

    await waitFor(
      () => cdp.eval(`document.body.innerText.includes(${JSON.stringify('Opened in ' + lastOpenResponse.activeViewName)})`),
      'Opened 3D view status in UI',
      10000,
    );

    // Switch viewport to 3D BIM mode in UI too and verify ready state
    const viewport3dOk = await cdp.eval(`(() => {
      const btn = Array.from(document.querySelectorAll('button')).find(b => b.textContent && b.textContent.trim() === '3D BIM');
      if (!btn) return false;
      btn.click();
      return Boolean(document.querySelector('canvas')) && Boolean(document.querySelector('[data-viewport-state="ready"]'));
    })()`);
    if (!viewport3dOk) {
      throw new Error('UI 3D BIM viewport did not remain in ready state with canvas.');
    }

    if (runtimeErrors.length > 0) {
      throw new Error(`Uncaught runtime JS errors in shipped UI: ${runtimeErrors.join('; ')}`);
    }

    console.log(JSON.stringify({
      status: 'PASS',
      autoOutputInfo,
      categorySummary,
      preRevitRegions: previewRegionBreakdown.counts.map(({ wallIds: _w, ...rest }) => rest),
      createdByRegion,
      passes: lastBuildResponse?.result?.build?.passes ?? [],
      openResponse: lastOpenResponse,
      outputRvtBytes: fs.statSync(outputFile).size,
      ipcCalls: ipcLogs.length,
    }, null, 2));
  } catch (err) {
    console.error('IPC logs tail:', ipcLogs.slice(-20));
    console.error('Last build response:', JSON.stringify(lastBuildResponse));
    throw err;
  } finally {
    try { ws?.close(); } catch {}
    try { edge.kill(); } catch {}
    try { host.kill(); } catch {}
    try { fs.rmSync(userDataDir, { recursive: true, force: true }); } catch {}
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
