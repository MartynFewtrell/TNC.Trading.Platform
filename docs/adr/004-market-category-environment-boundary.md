# ADR 004: Market category environment boundary

## Record metadata

- **Status:** Accepted
- **Substantive version:** 2
- **Authored:** 2026-06-05
- **Decision date:** 2026-12-29
- **Author:** GitHub Copilot, RPIR Plan coordinator
- **Decision participant:** Repository engineer, who selected the feature direction in Research.
- **Agreement evidence:** Research v10 records environment neutrality (v9) and the explicit exclusion of enabling IG Live (v10). The engineer's deliberate `rpir-implement` invocation on 2026-12-29 with attached Plan v2 signed off the listed Proposed ADR 004 v2 preimage (`730fae0b5c00f9740ba60579b23016ec2358cded2668b7e8445c1f545f24940d`).
- **Affected systems:** Environment-scoped Market Categories Application, SQL, API and Web paths; the existing applied-environment boundary.
- **Related decisions:** [ADR 001](001-durable-market-category-collection.md), [ADR 003](003-market-category-preview-and-status.md).

## Context and problem

Platform broker configuration can represent multiple broker environments. Market Categories currently operates against the applied environment; the API collector and SQL reads use that environment. Shared platform rules currently allow IG Demo sign-in and do not enable IG Live. Demo substitutes emulated trading and non-real data, but the collection feature must not be a Demo-specific implementation.

## Decision and conditions

### Environment-neutral collection

- **Choice and rationale:** Keep requests, interest, runs, snapshots and shared allowance keyed by environment ID. Work with the existing applied context and provider endpoint selection, without Demo/Live branching in the new feature. Paused or non-applied work stays with its original environment. If the context switches or becomes unavailable, stale work must not spend allowance or publish in another context.
- **Alternatives:** A Demo-specialized queue would require rework and could hide fixture-specific assumptions. A worker collecting every configured environment concurrently changes platform topology; it is not needed to preserve the established applied-environment behavior when switching between environments.
- **Selection and conditions:** Engineer directed identical behavior whichever environment is connected. The Plan preserves the evidenced single-applied-context model rather than introducing concurrent multi-environment collection. Use both environment kinds in controlled tests; do not weaken the real platform availability gate. Applies to Work Items 1–4.
- **Mutation compatibility:** Page-originated Interest, preview and retry bind the displayed environment through to the guarded write. Preserve the existing Interest revision and let legacy Interest clients without a displayed-environment precondition continue to address the environment applied when the API receives the request. They cannot detect a switch that happened before receipt; they must never write across a switch during processing.

### IG Live enablement

- **Choice and rationale:** Leave platform-wide Live sign-in, availability, account behavior and trading unchanged. Test equivalent feature logic with controlled Live-shaped context and provider fixtures, not a real Live connection.
- **Alternatives:** Enabling Live now would involve shared sign-in and account changes and production trading risk unrelated to saved instrument collection.
- **Selection and conditions:** Engineer selected a separate work scope for Live enablement. Neither this decision nor fixture success claims real Live operation. Applies to Work Items 2–4.

## Alternatives and reasoning

| Option | Benefit | Cost or limitation | Disposition |
| --- | --- | --- | --- |
| Environment-neutral feature with existing applied context | Durable isolation without platform changes | Cannot demonstrate real Live behavior while the platform gate remains | Selected scope |
| Demo-only feature | Simpler initial deployment assumptions | Divergent paths and later rework | Conflicts with engineer direction |
| Enable Live concurrently | Could exercise deployed Live inputs | Requires separate authorization and platform work | Explicitly out of scope |

## Consequences

- **Benefits:** Each environment retains its own saved state and consumption. Switching does not leak data or transfer work.
- **Risks and operational impact:** Test fixtures verify isolation and shared code paths, not Live behaviour or provider payload equivalence in deployment.
- **Recovery and dependencies:** Keep the applied-environment resolver and provider routing intact. Reapply a usable environment to resume its stored work; never migrate queued work to another environment as recovery.

## Standards and practice alignment

Keeps the repository's existing broker environment and authentication boundaries. No new authentication protocol, identity provider, credential handling or endpoint profile is introduced.

## Open items and decision conditions

| Item | Affected work | Owner | Resolution evidence | State |
| --- | --- | --- | --- | --- |
| Real Live runtime behavior | External to this Plan; limits what Work Items 2 and 3 can claim | Separate platform work | Separate approval and validation after platform enablement | Out of scope |

## References and implementation binding

- [Research brief v10: environment-neutral design](../copilot/001-market-categories-current-state/001-research-brief.md#environment-neutral-design) and [Research record](../copilot/001-market-categories-current-state/001-research-brief.md#research-record).
- **Associated Plan:** [Market category background collection, v2](../copilot/001-market-categories-current-state/001-implementation-plan.md). The Plan binds both named choices to Proposed ADR 004 v2 and owns delivery and acceptance.
- **Consumer convention:** Engineer-selected sequential ADRs in `docs/adr/`; no special renderer established.
