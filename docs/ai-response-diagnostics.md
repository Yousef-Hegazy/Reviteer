# Reviteer AI response diagnostics

## Trace location

Enabled desktop sessions write newline-delimited JSON to `%LOCALAPPDATA%\Reviteer\Diagnostics\ai-responses\responses-*.jsonl`. An empty file named `enabled` in that directory enables capture. Removing `enabled` stops new capture. Each desktop launch uses its own trace file, capped at 8 MiB. Reproduce in a fresh desktop process if that file is full.

```powershell
$traceDir = Join-Path $env:LOCALAPPDATA 'Reviteer\Diagnostics\ai-responses'
New-Item -ItemType Directory -Path $traceDir -Force | Out-Null
New-Item -ItemType File -Path (Join-Path $traceDir 'enabled') -Force | Out-Null
```

The desktop writes one entry per guided provider turn before it validates the conversion questions. Entries include UTC timestamp, job and attempt IDs, provider, requested and resolved model, finish reason, tool-call count, token usage, and decoded assistant text. Text is captured up to 65,536 characters and `textTruncated` identifies a longer response. Request messages, headers, credentials, and tool arguments are excluded. The trace redacts known credentials and secret patterns in captured text. Treat the files as local project data because assistant replies can contain drawing-derived text.

## Inspect a failed review

1. Build and launch Reviteer from a checkout that contains `AiResponseTrace`, then reproduce the failure. Use the failure time to locate the latest matching entry.
2. List recent entries without printing their content. Identify the final response for the affected `jobId` and `attemptId`. A tool-call response can legitimately have empty assistant text.

```powershell
$traceDir = Join-Path $env:LOCALAPPDATA 'Reviteer\Diagnostics\ai-responses'
$trace = Get-ChildItem -LiteralPath $traceDir -Filter 'responses-*.jsonl' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$entries = Get-Content -LiteralPath $trace.FullName -Tail 25 | ConvertFrom-Json
$entries | Select-Object timestampUtc, jobId, attemptId, resolvedModel, finishReason,
    toolCallCount, errorCode, textTruncated
```

3. Decode `assistantText` for the matching entry. Inspect its actual line breaks and the first content after the closing JSON value. If the parser reports that `<` follows a single JSON value, check for trailing markup, an additional structured object, or truncation. A `length` finish reason signals output truncation upstream. Preserve the response shape in a regression with synthetic content.

```powershell
$entries | Where-Object { $_.jobId -eq '<job-id>' -and $_.attemptId -eq '<attempt-id>' } |
    Select-Object -ExpandProperty assistantText
```

The write point is [AiToolCallingOrchestrator.cs](../src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.cs), immediately after the managed or personal provider returns. [ConversionQuestionSession.cs](../src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionSession.cs) then validates a batch. This is a trace of the decoded provider completion. Native streamed events are validated as they arrive, and the final record may have only finish and usage metadata. If no entry appears, confirm the marker, the running build, and whether the request passed readiness, authentication, and admission far enough to get a provider response.

## Why tools, not file upload

The AI reads the drawing through the read-only `reviteer.drawing.*` MCP tools (overview, layers, entities, texts, blocks, nearby, measure; each result paged and capped at 8 KB) instead of an uploaded file. DeepSeek cannot read DWG binary, and a DXF text export of a real drawing exceeds its input limit, so an upload would fail. The tools expose parsed content only after the user consents (NFR-14); the DWG/RVT binaries never leave the machine. See `DrawingMcpTool` and `AiToolCallingOrchestrator.Questions.cs`. A raw `drawing.dxfSection(handleRange)` tool is deliberately not built yet; add it behind the ODA converter only if entity-level snippets prove necessary.

## Simplified mode contract

Simplified (guided) mode asks questions in the chat and then builds, without Advanced mode. An AI-side failure (unparseable reply, tool loop, attempt cap) must never strand the user: `GuidedQuestionService.Run.cs` keeps any accepted questions and falls through to the deterministic build plan. Only transport, auth and budget errors stop the chat for a retry. A reply that is not valid JSON gets one tool-free JSON-only repair turn. Tool turns are capped at `MaxInvestigationRounds` (6), and a model that narrates conclusions beside its tool calls is moved straight to the JSON turn.

## Changing the model

- Managed mode: set `MANAGED_AI_MODEL` on the gateway (overrides `model` in `MANAGED_AI_RATE`; prices unchanged, the model is folded into the rate version).
- Personal-key providers and fallbacks: set `REVITEER_AI_MODEL` for the desktop process. A model chosen in a provider profile still wins.
