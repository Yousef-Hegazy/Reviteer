# Reviteer Managed AI Gateway

Hono Worker for authenticated budget admission and managed inference. Drizzle runs the same PostgreSQL ledger in Docker development and against a PostgreSQL-compatible production service.

## Local mock

1. Run `npm ci` and `docker compose up --wait`.
2. Copy `.dev.vars.example` to `.dev.vars`. Set `BETTER_AUTH_SECRET` to a random value of at least 32 characters.
3. Run `npm run db:migrate:local` and `npm run auth:migrate:local`.
4. Start the gateway with `npm run dev -- --ip 127.0.0.1`.
5. Run `npm run test:pilot` in a second terminal to exercise Better Auth sign-up, budget requests, and mock inference against the local database.

The test creates an isolated account and grants that account one monthly job. The mock is available only with loopback auth and database URLs and without Hyperdrive. Local PostgreSQL listens on port 55481. Stop it with `docker compose stop`.

## Local Neon database

Neon CLI stores pooled and direct connection strings in the ignored `.env.local` file. Set the same variables in the ignored `.dev.vars.neon` file along with the Better Auth settings from `.dev.vars.example`. Use the direct connection for migrations. Start the gateway against Neon with `npm run dev:neon`. The regular `npm run dev` command continues to use the local mock settings.

## Gateway contract

Authenticated requests carry a Better Auth bearer session and the enrolled device hash in `X-Reviteer-Device-Hash`. The entitlement record is the source of the monthly allowance.

| Endpoint | Purpose |
| --- | --- |
| `POST /v1/ai/status` | Verify the session without provider cost. |
| `POST /v1/ai/reserve` | Reserve the job using its input, output, attempt and optional OCR bounds. Return `estimatedMicroUsd` and `remainingJobs`. |
| `POST /v1/ai/chat` | Claim a unique attempt, enforce bounds, and settle provider usage. |
| `POST /v1/ai/close` | Release unused reservation. A job that already dispatched retains its monthly slot. |

The ledger counts money in integer microdollars. Rates are versioned. Input and output rates are expressed in microdollars per million tokens, OCR in microdollars per page. OCR counts toward the estimate. This gateway currently dispatches chat only. Unknown provider usage retains the full attempt ceiling. A repeated attempt ID does not dispatch again.

## Production configuration

Apply the Drizzle and Better Auth migrations to the production PostgreSQL service before binding it through Hyperdrive. Supply the HTTPS Better Auth base URL, secret, versioned rate table, and caps. Provision account entitlements and approved device hashes server-side. Leave `MANAGED_AI_LIVE_ENABLED` unset until desktop session provisioning and the pilot are approved. The DeepSeek key belongs in a Worker secret.
