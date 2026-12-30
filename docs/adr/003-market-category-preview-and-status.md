# ADR 003: Market category preview and status

## Record metadata

- **Status:** Accepted
- **Substantive version:** 1
- **Authored:** 2026-06-05
- **Decision date:** 2026-12-29
- **Author:** GitHub Copilot, RPIR Plan coordinator
- **Decision participant:** Repository engineer, who selected the feature direction in Research.
- **Agreement evidence:** Research v10 records preview-on-open (v3), Operator/Administrator permission (v4), and Operator retry and state in existing responses (v5). Bounded polling is the Research recommendation adopted by the Plan, not a separate Research selection. The engineer's deliberate `rpir-implement` invocation on 2026-12-29 with attached Plan v2 signed off the listed Proposed ADR 003 v1 preimage (`a69ea466bf0b527d06122b961cdd4d0519f2a9f30afe4623747f82ba01efe23b`).
- **Affected systems:** Platform API Market Categories routes and the Blazor market category list and drill-down.
- **Related decisions:** [ADR 001](001-durable-market-category-collection.md), [ADR 002](002-market-category-collection-admission.md), [ADR 004](004-market-category-environment-boundary.md).

## Context and problem

The Viewer-authorized Market Categories pages currently read saved SQL snapshots. A known category can be never collected or already collected with zero instruments. Operators want to inspect a category before deciding whether to save Interest. Starting a preview spends shared broker capacity when the background worker later runs, so opening a page must not confer that authority on a Viewer.

## Decision and conditions

### One-off preview before Interest

- **Choice and rationale:** An Operator or Administrator opening a never-collected category can initiate a one-off preview even when Interest is unticked. The interactive page uses an idempotent collection POST; saved GETs never write or call IG. Preview does not set Interest or enroll the category in scheduled refresh. A complete-empty snapshot counts as saved data and does not trigger a new preview.
- **Alternatives:** Requiring Interest before inspection denies the requested preview workflow. Collecting inside GET makes an otherwise read-only operation spend provider resources.
- **Selection and conditions:** The engineer selected opening an uninterested category as a trigger. The POST must recheck the current category, applied environment, snapshot and request state in SQL; repeat opens must not restart a terminal failure. Applies to Work Items 1, 3 and 4.

### Preview and retry authority

- **Choice and rationale:** Require the existing Operator policy for preview and explicit eligible retry, allowing Operators and Administrators. Viewers can observe saved request state, including work queued from Interest, but cannot create or retry it.
- **Alternatives:** Allowing Viewers would make opening a page able to spend shared capacity; that Research recommendation was not selected. Denying Viewers progress status would unnecessarily hide useful read-only information.
- **Selection and conditions:** Engineer selected Operator/Administrator-only preview and Operator-only retry. UI controls are not enforcement. Use existing authorization and safe outcomes; no credentials, provider bodies or lease details in browser responses. Applies to Work Items 3 and 4.

### Request state and refresh

- **Choice and rationale:** Add request state to existing category-list and instrument-page responses and return saved state from the collection POST. The drill-down uses bounded polling of saved data for nonterminal work and stops on a terminal result, category change or disposal. Use indeterminate progress for queued/running and explanatory messages for waiting and failure.
- **Alternatives:** A separate status route adds a client request and another API contract. SignalR push could reduce polling delay but adds infrastructure between API and Web. A spinner for a closed window suggests progress that cannot occur.
- **Selection and conditions:** Engineer agreed to carrying state in existing responses plus the POST. The Plan adopts the Research polling recommendation; cadence and Radzen component wiring are implementation details. Preserve existing snapshot state, paging and error semantics. Applies to Work Items 3 and 4.

## Alternatives and reasoning

| Option | Benefit | Cost or limitation | Disposition |
| --- | --- | --- | --- |
| Operator POST plus saved status on existing reads | Explicit permission and a clear separation of reads and work | Needs additive API fields and Web polling | Selected contract |
| Viewer-triggered downloads | Fewer barriers to preview | A Viewer could spend shared allowance | Engineer chose not to allow it |
| Push notifications | Faster UI updates | New infrastructure for a bounded status check | Not selected for this delivery |

## Consequences

- **Benefits:** Preview supports the Interest decision without weakening authorization or misrepresenting saved prices as live.
- **Risks and operational impact:** Eligible preview requests consume the same allowance as scheduled collection; an uninterested preview can become stale. Poll from the drill-down at a bounded cadence; do not make the entire catalogue keep polling.
- **Recovery and dependencies:** API responses are additive for existing consumers. Release the compatible API before relying on new Web actions, and keep saved data browsable after failures, including failed refresh of a category with a last-good snapshot.

## Standards and practice alignment

Uses the existing Viewer and Operator API policies and the repository's existing Radzen Blazor component dependency. The protected saved-snapshot cursor contract is unchanged.

## Open items and decision conditions

| Item | Affected work | Owner | Resolution evidence | State |
| --- | --- | --- | --- | --- |
| Role enforcement and polling lifecycle | Work Item 3 | API and Web implementation | API authorization tests and component tests for POST counts, terminal states and disposal | Pending delivery verification |

## References and implementation binding

- [Research brief v10: mechanism](../copilot/001-market-categories-current-state/001-research-brief.md#recommended-mechanism), [loading indicator](../copilot/001-market-categories-current-state/001-research-brief.md#loading-indicator-radzen) and [Research record](../copilot/001-market-categories-current-state/001-research-brief.md#research-record).
- **Associated Plan:** [Market category background collection, v2](../copilot/001-market-categories-current-state/001-implementation-plan.md). The Plan binds the three named choices to Proposed ADR 003 v1 and owns delivery and acceptance.
- **Consumer convention:** Engineer-selected sequential ADRs in `docs/adr/`; no special renderer established.
