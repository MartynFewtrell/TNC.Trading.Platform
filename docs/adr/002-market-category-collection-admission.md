# ADR 002: Market category collection admission

## Record metadata

- **Status:** Accepted
- **Substantive version:** 2
- **Authored:** 2026-06-05
- **Decision date:** 2026-12-29
- **Author:** GitHub Copilot, RPIR Plan coordinator
- **Decision participant:** Repository engineer, who selected the feature direction in Research.
- **Agreement evidence:** Research v10 records next-window waiting (v2), allowance waiting with per-cause handling (v6–v7), and no fixed page-count cap (v8). The engineer's deliberate `rpir-implement` invocation on 2026-12-29 with attached Plan v2 signed off the listed Proposed ADR 002 v2 preimage (`6775cf0eef5f4fbce9dc3e06b58242383d942597e8050146b224a1ccb94c7a03`).
- **Affected systems:** Application schedule, allowance and retry policies; IG instrument gateway; SQL publication; collection status.
- **Related decisions:** [ADR 001](001-durable-market-category-collection.md), [ADR 003](003-market-category-preview-and-status.md).

## Context and problem

Collection currently runs inside a configured trading window. Catalogue, session and instrument HTTP requests spend the same operator-approved daily non-trading allowance. Several different budget and provider outcomes currently collapse into the same reason. The IG gateway and SQL complete-snapshot validator both have fixed page and result caps, even if a larger category could fit the schedule and allowance.

## Decision and conditions

### Trading window

- **Choice and rationale:** Queue outside the window, show the next eligible opening when known, and make no provider request until eligible. Stop and discard incomplete work at closure without replacing the saved snapshot. If an otherwise viable attempt had a full window and still could not finish before closure, report a terminal timing reason instead of restarting it indefinitely.
- **Alternatives:** Calling IG outside hours would require changing the protected schedule and consumption policy. Rejecting new requests when closed would force the user to return to the page. Neither meets the selected behavior.
- **Selection and conditions:** Engineer selected next-window waiting. An on-demand claim can cross scheduled slots in one open window while the catalogue and other publication guards remain valid. A scheduled claim stays bound to its own slot. Do not classify a late start, earlier interruption, or mid-run schedule/catalogue change as evidence that a category cannot fit a full window. Applies to Work Items 2–4.

### Allowance and provider failures

- **Choice and rationale:** Distinguish ordinary exhaustion (wait for the next eligible trading day), unset/zero allowance (wait for configuration), and provider timeout, unavailability or rate limit (bounded increasing-delay retry within the window). Invalid data or exhausted transient retries fail with safe reasons and explicit Operator retry. Failure due to needing more than a full day's approved allowance is not retried until the allowance can cover the known cost.
- **Alternatives:** Failing on any budget denial wastes opportunities after the daily reset; blindly retrying every denial can consume every day's quota or spin when quota is unset. Per-cause handling protects shared capacity and shows the right next action.
- **Selection and conditions:** Engineer selected waiting with per-cause handling. Every actual provider request, including session creation and re-authentication, stays subject to the shared atomic allowance and schedule checks; charges already made are not refunded. Applies to Work Items 2–4.

### Provider page counts

- **Choice and rationale:** Remove fixed total-page and result-count caps at retrieval and publication, not the existing per-page size or completeness checks. Require capacity for at least a session and first page before discovery. From validated first-page metadata, compare a fresh attempt's session plus all pages against full daily capacity, and still-needed pages against the actual remainder after all recorded calls. Auth replay spends allowance but does not reduce the count of still-needed pages. Recheck every actual charge.
- **Alternatives:** Keeping the current caps rejects otherwise valid data. Streaming or SQL staging could reduce peak memory but would change the atomic publication design; defer it unless operating evidence reopens that constraint. Avoid preallocating from untrusted declared totals.
- **Selection and conditions:** The engineer directed that no fixed maximum be assumed and expects fewer than 100 pages in practice. That estimate is a risk input, not a limit. This decision does not promise infinite memory or SQL transaction capacity. Applies to Work Items 2 and 4.

## Alternatives and reasoning

| Option | Benefit | Cost or limitation | Disposition |
| --- | --- | --- | --- |
| Wait with cause-specific outcomes | Respects the window and shared allowance while continuing after disconnect | Needs reason-bearing admission checks and durable retry state | Selected in Research |
| Reject or collect immediately | Simpler state transitions | Forces manual intervention or spends outside policy | Not selected |
| Keep fixed category totals | Predictable upper bound for memory | Rejects valid categories independently of approved capacity | Conflicts with engineer direction |

## Consequences

- **Benefits:** Operator guidance distinguishes waiting, configuration action and failure. Known oversized categories do not repeatedly spend the allowance.
- **Risks and operational impact:** Memory and transaction duration still grow with legitimate results. Concurrent scheduled/manual activity and auth replay can consume capacity after a fit check; the worker must still reserve every real call and never publish partial data.
- **Recovery and dependencies:** Use the existing schedule, shared allowance, IG page metadata and complete-snapshot transaction. Classify unexpectedly large or slow provider responses using saved diagnostics; changing the window, provider caps or publication architecture requires a separate decision.

## Standards and practice alignment

Preserves the repository's [schedule and request accounting](../wiki/runtime-behavior.md#market-category-instrument-collection), including the start-inclusive, end-exclusive window and existing provider validation semantics.

## Open items and decision conditions

| Item | Affected work | Owner | Resolution evidence | State |
| --- | --- | --- | --- | --- |
| Real allowance, page counts and time to publish | Work Items 2 and 4 | Platform operator after delivery | Inspect saved usage, page counts and elapsed time in an authorized deployment; synthetic boundary coverage is required before delivery | Operational facts unobserved |

## References and implementation binding

- [Research brief v10: mechanism](../copilot/001-market-categories-current-state/001-research-brief.md#recommended-mechanism), [category size](../copilot/001-market-categories-current-state/001-research-brief.md#category-size) and [Research record](../copilot/001-market-categories-current-state/001-research-brief.md#research-record).
- **Associated Plan:** [Market category background collection, v2](../copilot/001-market-categories-current-state/001-implementation-plan.md). The Plan binds the three named choices to Proposed ADR 002 v2 and owns delivery and acceptance.
- **Consumer convention:** Engineer-selected sequential ADRs in `docs/adr/`; no special renderer established.
