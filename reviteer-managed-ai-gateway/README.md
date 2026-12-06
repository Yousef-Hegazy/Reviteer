# Reviteer Managed AI Gateway

Hono Worker for authenticated budget admission and managed inference. Drizzle runs the same PostgreSQL ledger in Docker development and against a PostgreSQL-compatible production service.

## Isolated local Worker

1. Run `npm ci` and `docker compose up --wait`.
2. Copy `.dev.vars.example` to the ignored `.dev.vars`. Set `BETTER_AUTH_SECRET` to a random value of at least 32 characters.
3. Run `npm run db:migrate:local` and `npm run auth:migrate:local`.
4. Start the Worker on loopback with `npm run dev -- --local --ip 127.0.0.1 --port 8787`.
5. Run `npm run test:policy` to exercise quotes, admission, rate-revision checks, production bypass denial, settlement, and replay protection against local PostgreSQL.
6. For an explicitly authorized live-provider smoke, set `MANAGED_AI_LIVE_ENABLED=1` and `DEEPSEEK_API_KEY` only in ignored `.dev.vars`, then run `npm run test:pilot` against the same loopback Worker and isolated database.

The live smoke creates a throwaway local account with one job, performs a free over-budget quote check, dispatches two bounded provider requests as one read-only tool turn, confirms both measured settlements, verifies a duplicate attempt is rejected, and deletes its database rows. It prints only the actual provider models and aggregate token/cost values. Never commit `.dev.vars`, auth tokens, account data, or provider credentials. Local PostgreSQL listens on port 55481. Stop it with `docker compose stop`.

## Local Neon database

Neon CLI stores pooled and direct connection strings in the ignored `.env.local` file. Set the same variables in the ignored `.dev.vars.neon` file along with the Better Auth settings from `.dev.vars.example`. Use the direct connection for migrations. Start the gateway against Neon with `npm run dev:neon`. The regular `npm run dev` command continues to use the local mock settings.

## Gateway contract

Authenticated requests carry a Better Auth bearer session and the enrolled device hash in `X-Reviteer-Device-Hash`. The entitlement record is the source of the monthly allowance.

| Endpoint | Purpose |
| --- | --- |
| `POST /v1/ai/status` | Verify the session without provider cost. |
| `POST /v1/ai/quote` | Quote the job allowance or an exact chat payload. A dispatch quote includes its stable `attemptId` and the admitted `rateVersion`. |
| `POST /v1/ai/reserve` | Reserve the job using its quoted rate revision and limits. Return `estimatedMicroUsd`, `remainingJobs`, model and rate revision. |
| `POST /v1/ai/chat` | Revalidate the same per-dispatch quote, claim the unique attempt, enforce ceilings before provider dispatch, and settle measured usage. |
| `POST /v1/ai/close` | Release unused reservation. A job that already dispatched retains its monthly slot. |

The ledger counts money in integer microdollars. A managed job reserves at most `$0.05`, and all active reservations and unsettled dispatch ceilings share a `$0.10` global ceiling. Input and output rates are expressed in microdollars per million tokens, OCR in microdollars per page. OCR counts toward the estimate. The managed desktop quotes the same provider payload immediately before every chat dispatch; rate changes between quote and admission or quote and dispatch fail closed. An attempt that estimates above the job allowance is rejected before the paid provider request. Unknown provider usage retains its full attempt ceiling. Actual provider model, token usage, and settlement are returned. A repeated attempt ID does not dispatch again.

Ledger bypass can only be enabled for an explicitly marked development Worker with loopback auth and a separate development flag. Production always uses the entitlement ledger, including for configured super-admin accounts.

## Production configuration

Apply the Drizzle and Better Auth migrations to the production PostgreSQL service before binding it through Hyperdrive. Supply the HTTPS Better Auth base URL, secret, versioned rate table, and caps. Provision account entitlements and approved device hashes server-side. Leave `MANAGED_AI_LIVE_ENABLED` unset until desktop session provisioning and the pilot are approved. The DeepSeek key belongs in a Worker secret.

### Standards PDF OCR

The desktop sends eligible PNGs from explicitly selected scanned pages to the existing authenticated gateway at `/v1/ai/ocr`. One review reserves one managed slot and a ceiling for its selected pages. Each page has its own attempt ID. A live rate table must budget at least 225 micro-US dollars per page for DeepSeek OCR. The upstream key stays in the gateway.

For a provisioned Windows pilot account, `REVITEER_MANAGED_AI_SESSION_FILE` points to a current-user DPAPI-protected JSON blob containing `sessionToken`, `hardwareFingerprintHash`, and `expiresAtUtc`. The hash must match the account entitlement. The desktop rejects expired sessions and sends no request without a valid session and Revit readiness. Provision the blob through the approved sign-in flow.

### Desktop gateway URL

Release desktop builds pin the gateway host at build time: pass `-p:ManagedAiGatewayDefaultUrl=https://<gateway-host>` (empty by default, so an unset Release build reports "no gateway URL configured" and contacts nothing). Environment overrides apply to Debug builds only.

### Deployment bindings and secrets

`wrangler.jsonc` enables `nodejs_compat` and declares `HYPERDRIVE` (pooled PostgreSQL; replace the placeholder id with `wrangler hyperdrive create`), `AUTH_KV` (Better Auth rate-limit counters; replace the placeholder id), and the `API_RATE_LIMITER` / `AUTH_RATE_LIMITER` per-IP rate-limit bindings. Set secrets with `wrangler secret put BETTER_AUTH_SECRET` and `wrangler secret put DEEPSEEK_API_KEY`; set the other `MANAGED_AI_*` values as vars. Verify with `pnpm exec wrangler deploy --dry-run`. Unauthenticated traffic is limited per IP and rejected on a malformed bearer token before any database connection opens; one pooled connection serves auth and the ledger per request.

### Device enrollment

`POST /v1/ai/enroll` (valid session and matching device hash) returns a random `deviceKey` once. Afterwards every request must send `X-Reviteer-Device-Proof: <unix-seconds>.<hex HMAC-SHA256(deviceKey, "<unix-seconds>.<deviceHash>.<operation>")>` (5 minute skew). Set `MANAGED_AI_REQUIRE_DEVICE_PROOF=1` to also refuse accounts that have not enrolled. Apply migration `0003_device_key.sql`. The desktop must store the key with DPAPI and send the header (not yet wired in the desktop client).
