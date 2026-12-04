# Sprint 6 Managed AI Allowance and Accounting Policy

This policy defines the Free and Pro managed AI pilot allowance, entitlement source, spend caps, and conversion accounting rules for Sprint 6 ([#78](https://github.com/Yousef-Hegazy/Reviteer/issues/78)), complementing the [Sprint 6 AI privacy, Revit readiness, and pilot acceptance contract](sprint-6-ai-readiness-contract.md) ([#77](https://github.com/Yousef-Hegazy/Reviteer/issues/77)) so [#81](https://github.com/Yousef-Hegazy/Reviteer/issues/81) can implement server-side admission and accounting.

## Proposed pilot allowance and activation prerequisites

| Tier | Proposed monthly allowance | Status |
| --- | --- | --- |
| Free | 3 managed conversions / month | Proposed for pilot; configurable pending commercial approval and observed spend/margins (FR-23, NFR-15) |
| Pro | 30 managed conversions / month | Proposed for pilot; configurable pending commercial approval and observed spend/margins (FR-23, NFR-15) |
| Personal key (BYOK) | Provider's own quota | Active per FR-22; consumes zero managed allowance slots and zero managed conversion spend |

### Mandatory pilot activation prerequisites (fail-closed)

Managed inference MUST remain disabled until all of the following prerequisites are approved and configured:

1. **Approved spend caps:** Valid, non-zero **per-request output**, **cumulative per-job**, and **global pilot** spend caps are configured server-side. Missing, invalid, or unapproved caps close managed admission immediately (`0` paid calls).
2. **Commercial and pilot approval:** Pilot owner and commercial sign-off on the Free/Pro allowance values and unit economics based on observed pilot spend and margins (NFR-15).
3. **Readiness and privacy contract:** All controls in [the Sprint 6 readiness contract](sprint-6-ai-readiness-contract.md) are active.

## Entitlement, eligibility, and reset timing

- **Server-owned entitlement source:** Entitlements, tier (`Free` or `Pro`), monthly allowance balances, reservations, and spend ledgers are stored server-side (Neon Postgres) for signed-in eligible accounts authenticated via short-lived JWTs and hardware-bound proxy auth (SEC-01). Local client state is display-only and never authoritative.
- **Eligibility:** An account must be signed in, active in the pilot entitlement ledger, pass the local Revit readiness gate (fresh successful ping over the current-user Named Pipe, supported Revit version, compatible bridge protocol, and build capability), and have valid explicit user consent for the active input revision and provider/OCR terms (NFR-14).
- **Monthly reset timing:** Allowances reset at **00:00 UTC on the 1st day of each calendar month** (`YYYY-MM-01T00:00:00Z`).
- **Admission-month binding:** A logical job's allowance slot is bound to its **admission month** (the UTC calendar month in which the atomic pre-dispatch reservation was created). Retries or continuations of that same logical job across a UTC month boundary do **not** consume a second conversion from the new month's allowance.

## Logical job identity and provider pinning

- **One logical job per conversion intent:** Each user conversion intent creates one stable logical `job_id` bound to the project and conversion intent, using idempotent request IDs for dispatch and settlement.
- **Provider and credential pinning:** The selected provider (`managed` or a named personal profile), model, and credential profile are pinned to the logical job at creation (FR-22). Changing provider, model, or credential profile requires a deliberate restart or handoff (a new logical job for a new managed intent, or local/Advanced mode without managed AI).
- **Zero spend on blocked jobs:** A disconnected Revit bridge, missing consent, missing caps, or a rejected managed job triggers **zero** paid conversion calls (NFR-12).

## Accounting lifecycle: reserve, debit, reconcile, release

1. **Conservative pre-dispatch estimate:** Before any paid dispatch, compute a conservative worst-case spend estimate from **versioned rate tables**, uncached input tokens, maximum output tokens, bounded tool loops, retry headroom, and any applicable managed OCR pages (FR-23, NFR-12).
2. **Atomic reservation:** Server-side admission atomically reserves `1` conversion allowance slot (in the admission month) and `estimated_spend` against both the per-job/account and global spend caps. If the account lacks allowance, or if per-job or global caps would be exceeded, reject the job before any provider or managed OCR call.
3. **Debit at first billable dispatch:** The reserved `1` conversion allowance slot transitions from `reserved` to `debited` at the **first billable dispatch** (the first actual managed provider or managed OCR call for that `job_id`).
4. **Pre-dispatch release:** If the job is cancelled by the user, rejected by pre-dispatch gates (e.g., Revit bridge disconnected), or expires before any billable dispatch occurs, release `100%` of the reserved allowance slot and `100%` of the reserved spend.
5. **Post-dispatch debit retention:** Once the first billable dispatch has occurred, the `1` conversion allowance debit is **kept** regardless of downstream outcome—including provider/network/tool failure, post-dispatch cancellation, or a user-approved partial RVT export.
6. **Same-intent retries and local Revit operations:** Network reconnects, retries for the same logical `job_id`, and local Revit Build or RVT reopen retries do **not** add a second allowance debit.
7. **Independent spend tracking and reconciliation:**
   - Track actual managed inference spend independently of RVT completion.
   - Reconcile every provider attempt—including applicable managed OCR calls—against actual usage and settle against the job's spend ledger even when no RVT completes.
   - Release unused spend reservations back to the global/account spend pool when safe (on job completion, post-dispatch failure/cancellation settlement, or reservation expiry), retaining only actual incurred spend.
   - Apply current versioned rate estimates and remaining per-job and global spend caps to any retry attempt within the same logical job; block further paid calls if the per-job or global cap is reached.

## Personal provider keys (BYOK)

- Personal provider profiles authenticate directly using the user's DPAPI-protected local key (SEC-01, SEC-04) and consume the **provider's own quota** (FR-22).
- Personal-key conversion jobs create **zero** managed allowance reservations or debits and **zero** managed conversion spend reservations.
- Local Revit readiness, NFR-14 consent/minimization, and pinned job/provider rules still apply. If a user separately invokes managed cloud OCR with explicit consent, only that managed OCR usage is subject to managed OCR accounting.

## Outcome walkthrough matrix

| Scenario | Paid calls allowed? | Allowance slot impact | Spend ledger impact |
| --- | --- | --- | --- |
| **Pre-dispatch cancellation, rejection, or expiry** (e.g., Revit bridge disconnected, missing consent, user cancels before first call) | None (`0` calls) | `1` reserved slot released (`0` debited) | `100%` of spend reservation released |
| **Missing or exhausted global/per-job caps** | None (`0` calls) | Admission closed (`0` reserved, `0` debited) | `0` reserved, `0` spent |
| **Post-dispatch failure or cancellation** (error/cancel after ≥1 billable call, no RVT completed) | Up to failure/cancel | `1` debit kept in admission month | Actual spend reconciled for all attempts; unused reservation released |
| **User-approved partial RVT export** | Yes (completed) | `1` debit kept in admission month | Actual spend reconciled; unused reservation released |
| **Retry across UTC month reset** (admitted `2026-12-31T23:55Z`, retried `2027-01-01T00:05Z` for same `job_id`) | Yes, if remaining per-job/global caps allow | `1` debit in December only (`0` debited in January) | Versioned estimate/caps applied to retry; actual spend reconciled per attempt |
| **Local Revit Build / reopen retry or Advanced mode handoff** | `0` additional managed AI calls | `0` additional debits | `0` additional managed spend |
| **Personal provider key (BYOK)** | User's provider quota | `0` managed slots reserved or debited | `0` managed conversion spend |
