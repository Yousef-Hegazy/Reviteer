# Conversion pipeline integration

The native host registers trusted directories per role. Until the native file-selection flow supplies them, set `REVITEER_IMPORT_ROOT`, `REVITEER_PROFILE_ROOT`, `REVITEER_TEMPLATE_ROOT`, and `REVITEER_OUTPUT_ROOT` in the host environment before launch. Unconfigured roles reject all paths. These settings must not come from web messages. Each root must already exist; network paths and reparse points are rejected.

Photino methods are `conversion.start` (payload: `cadPaths`, `profilePath`, `templatePath`, `outputPath`), `conversion.poll` (payload: `id`), and `conversion.cancel` (payload: `id`). Polling drains ordered progress updates and returns the final result or error once, then removes the job. The bridge processes builds on the Revit host; cancellation is effective before dispatch. The existing Revit pipe protocol cannot cancel an already dispatched build, so the job continues until that build returns its actual outcome.

The current single-floor geometry supports straight CAD boundary segments and reports unsupported curved polylines, unhosted openings, unmapped layers, and external references as warnings. Referenced drawings must be supplied as separate CAD inputs.
