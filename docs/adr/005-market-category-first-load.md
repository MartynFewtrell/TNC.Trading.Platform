# ADR 005: Market category first-load request

## Record metadata

- **Status:** Accepted
- **Substantive version or snapshot:** 1
- **Authored:** 2026-12-31
- **Decision date:** 2026-12-31
- **Authors:** RPIR Plan coordinator
- **Decision participants and roles:** Repository engineer; Research v1 records the engineer's selected direction.
- **Agreement evidence:** Research v1, “ADR inputs and remaining gaps,” records the engineer's selection of a durable saved request, next-window waiting, and Operator/Administrator trigger authority. The engineer's deliberate `rpir-implement` invocation on 2026-12-31 with the attached Market categories first-load download Plan v1 signed off the exact Proposed ADR 005 snapshot 1 bound in that Plan's “Architectural choice coverage and ADR binding.”
- **Affected systems:** Market Categories application and SQL persistence, Platform API and background collector, and the Blazor Market Categories page.
- **Related decisions:** [ADR 001: Durable market category collection](001-durable-market-category-collection.md), [ADR 002: Market category collection admission](002-market-category-collection-admission.md), [ADR 003: Market category preview and status](003-market-category-preview-and-status.md), and [ADR 004: Market category environment boundary](004-market-category-environment-boundary.md).
- **Source revisions:** Research v1, [Market categories first-load download](../copilot/002-market-categories-first-load/001-research-brief.md).

## Context and problem

The Market Categories page currently reads saved catalogue data but does not initiate a first download. A fresh applied environment can therefore have no saved category snapshot even after the operator has configured the IG credentials and approved daily request allowance. The scheduled category prerequisite can also fail before setup is complete, and a failed cycle can make the current slot appear unavailable until the next trading day.

Research v1 identifies existing SQL-backed collection requests, the API-hosted collector, schedule and allowance guards, and bounded page polling as reusable mechanisms. It also notes that the suspected pre-setup slot failure has not been confirmed in a running system. Initial catalogue collection spends the shared allowance, including a session and category request and possibly a replay.

## Decision and conditions

### First-load trigger and execution

- **Choice and rationale:** For an applied environment with no saved category snapshot, use an idempotent Operator/Administrator-authorized API request persisted in SQL and processed by the background collector through the existing guarded catalogue refresh path. Return saved request state through the existing Market Categories read contract and have the page poll at a bounded cadence. Durable work survives page closure and does not couple provider calls to an interactive request.
- **Realistic alternatives and reasoning:** Calling the existing synchronous refresh from the page requires less new persistence, but holds the browser request open for provider work, can be cancelled when the page closes, and does not provide durable pending state. Doing the work inside an interactive read would also conflict with the existing separation of read and write behavior. Fixing scheduled-slot consumption alone can allow a later scheduled retry but provides no first-load trigger or pending status.
- **Actual selection or pending state:** Research v1 records the engineer's selection of the durable saved request. This ADR remains Proposed until the applicable Implement sign-off and recording process.
- **Conditions and affected Work Items:** Start only when the applied environment has no saved category snapshot and required credentials and configured allowance are present. Do not start a page-triggered download when setup is missing. Restrict triggering to Operators and Administrators; preserve ADR 003's Operator-only retry authority. Keep Viewer reads available, scoped to saved request state. Preserve the environment boundary, shared allowance, schedule guard, and existing per-category request admission. A request outside the trading window waits for the next eligible window. These conditions apply to Work Items 1 and 3 in the associated Plan.

## Alternatives and reasoning

| Option | Evidence and benefits | Costs, risks, limitations | Disposition and reason |
| --- | --- | --- | --- |
| Durable SQL catalogue request processed by the collector | Reuses existing persistence, background processing, schedule and allowance guards; page closure does not cancel work | Adds request state, API contract, processing coordination, SQL changes and UI polling | Selected by the engineer in Research v1 |
| Call the synchronous refresh from the page | Reuses the existing refresh endpoint with less new state | Ties provider work to browser request lifetime and lacks durable pending state | Not selected; inconsistent with the required pending behavior |
| Repair scheduled-slot consumption only | Allows a scheduled retry after eligible setup changes | Does not trigger first load from the page or expose durable pending state | Necessary supporting repair, but insufficient alone |

## Consequences

- **Benefits:** First-load work can continue after page closure, be observed from saved state, and publish the catalogue through the existing guarded path.
- **Risks and technical debt:** Request state must remain distinct from per-category admission unless an extension demonstrably preserves its current rules. Concurrent hosts and scheduled work must not cause unsafe duplicate processing or publication. Idempotent request admission does not claim exactly-once provider delivery.
- **Operational impact:** The initial download consumes the shared daily allowance and remains within the trading window. Waiting, failure, and retry states must be safe and actionable; missing setup must not create work.
- **Reversibility and recovery constraints:** Keep persisted request and catalogue history. Do not add cleanup or migration reversal behavior that discards existing state; any schema rollout must preserve compatibility and existing request semantics.
- **Dependencies:** The applied-environment boundary and the schedule, allowance, and authorization rules in ADRs 002–004 remain in force.

## Standards and practice alignment

This decision extends the SQL-backed collection and saved-state response patterns in ADRs 001 and 003. It does not introduce an external service or alter platform authentication. No special ADR renderer is established by the consumer convention.

## Open items and decision conditions

| Item | Consequence / affected work | Owner or owner-to-identify | Resolution evidence / route | State |
| --- | --- | --- | --- | --- |
| Whether a pre-setup scheduled slot actually failed in a running environment | Diagnosis of the reported “tomorrow” symptom; Work Item 2 | Platform operator for any available historical runtime evidence; Implement for controlled behavior tests | Inspect the applied environment's current-day cycle state and available collector logs. A failed slot supports the occurrence but may not identify its precise cause; controlled tests must distinguish missing setup from ordinary allowance exhaustion. | Runtime occurrence unverified; not a prerequisite for implementing the source-supported correction |

## References and implementation binding

- [Research v1: scope and evidence](../copilot/002-market-categories-first-load/001-research-brief.md#answer-and-scope), [selected architectural choices](../copilot/002-market-categories-first-load/001-research-brief.md#adr-inputs-and-remaining-gaps), and [recommended approach](../copilot/002-market-categories-first-load/001-research-brief.md#recommendation-and-validation).
- **Associated Plan:** [Market categories first-load implementation plan, v1](../copilot/002-market-categories-first-load/002-implementation-plan.md). The Plan binds this ADR's first-load trigger and execution choice to Work Items 1 and 3 and owns delivery and acceptance.
- **Coverage binding:** The associated Plan identifies this ADR as Proposed v1, records the Research v1 selection and conditions, and maps the choice to Work Items 1 and 3.
- **Renderer or consumer convention:** Engineer-selected sequential three-digit ADRs in `docs/adr/` using the Toolkit template; no special renderer established.
