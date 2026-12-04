const report = Promise.withResolvers();
globalThis.self = { postMessage: report.resolve };

await import('../../../src/Reviteer.Desktop.UI/src/features/qa-reports/workers/qaExport.worker.ts');
const chunks = [];
for await (const chunk of process.stdin) chunks.push(chunk);
self.onmessage({ data: JSON.parse(Buffer.concat(chunks).toString('utf8')) });
process.stdout.write(Buffer.from(await (await report.promise).arrayBuffer()));
