# ADR 001: Durable market category collection

## Record metadata

- **Status:** Accepted
- **Substantive version:** 2
- **Authored:** 2026-06-05
- **Decision date:** 2026-12-29
- **Author:** GitHub Copilot, RPIR Plan coordinator
- **Decision participant:** Repository engineer, who selected the feature direction in Research.
- **Agreement evidence:** Research v10 records selection of the SQL queue in v6 and agreement on trigger provenance and same-slot skipping in v5. The engineer's deliberate `rpir-implement` invocation on 2026-12-29 with attached Plan v2 signed off the listed Proposed ADR 001 v2 preimage (`d02df897361af9ed64a88ced83a53cdaeae47a7c7bb721278d2b89092dacbb3c`).
- **Affected systems:** Application collection and interest use cases, SQL Server and EF Core, and the API-hosted collector.
- **Related decisions:** [ADR 002](002-market-category-collection-admission.md), [ADR 003](003-market-category-preview-and-status.md), [ADR 004](004-market-category-environment-boundary.md).

## Context and problem

Market category instrument snapshots currently come from scheduled SQL-backed collection. The interest write and instrument read do not start collection. Scheduled publication is fenced by a day/slot cycle lease and a category attempt. A browser can disconnect before a snapshot exists, and a future second API instance must not process the same work concurrently or overwrite a newer snapshot after losing its lease.

## Decision and conditions

### SQL request queue

- **Choice and rationale:** Persist work in SQL Server and process it in the existing API collector. Enqueue on a newly saved Interest selection; also reconcile current, already-selected categories without a snapshot or a request that explains their state. Authorized preview and retry are separate enqueue triggers. Queue state survives browser and API restarts; uniqueness and a fenced claim coordinate replicas even though one API instance is expected initially.
- **Alternatives:** An in-process task or channel can reduce pickup delay but loses work and coordination on restart; a synchronous instrument GET couples the browser to provider latency and violates read-only GET. Neither is the delivery mechanism. Use collector polling, not an in-process wake-up dependency.
- **Selection and conditions:** The engineer selected SQL durability. Claim ownership must guard both provider spending and publication. Catalogue removal must make stale work ineligible without deleting observations; an explicit terminal failure must not be requeued automatically just because no snapshot exists. Applies to Work Items 1 and 2.

### Publication and run provenance

- **Choice and rationale:** Record whether a complete run was scheduled or on demand. Backfill existing runs as scheduled. Validate on-demand publication against its request fence and atomically publish the snapshot, run, observations and request result. Preserve the scheduled path's lease and catalogue prerequisite. Keep scheduled uniqueness per environment, category, day and slot; key an on-demand success to its durable request rather than treating it as another scheduled run.
- **Alternatives:** Sharing the existing complete-run uniqueness index would reject a legitimate request publication in an occupied slot; adding a trigger column without a shared claim and pre-fetch check would still allow duplicate provider work. Keep uniqueness rules and coordination as complementary safeguards.
- **Selection and conditions:** The engineer agreed to trigger provenance and skipping a scheduled category after on-demand success in the same slot. A shared admission guard prevents concurrent collection; a scheduled run can satisfy an overlapping pending request without a second download if it produced a suitable current snapshot. Keep historical observations through category removal, and reject stale publication. Applies to Work Items 1, 2 and 4.
- **Overlap and recovery:** Attribute on-demand success to the slot current at guarded publication. A claim conflict defers a still-eligible scheduled attempt; only a published usable result counts as coverage. Bound each call within live claim ownership. An interrupted outbound request might already have reached IG; retain its charge, reject stale follow-on calls and publication, and do not claim exactly-once HTTP delivery.

## Alternatives and reasoning

| Option | Benefit | Cost or limitation | Disposition |
| --- | --- | --- | --- |
| SQL request table with the existing collector | Durable state and coordination across replicas | Migration, fenced claims and new publication path | Selected in Research |
| In-process channel | Fast pickup, little persistence code | Work is lost on restart; no shared status | Not selected as the work store |
| Synchronous GET | No queue to operate | Makes reading spend allowance and depend on IG | Outside the read boundary |

## Consequences

- **Benefits:** Work continues without a browser; completed runs and pending requests are distinguishable; loss of a lease cannot authorize stale publication.
- **Risks and operational impact:** Queue/claim handling adds SQL activity and stored request metadata. Recheck category, environment and window before spending and publication; use existing locks in a consistent order. Retain request state and run history; no new automatic purge is part of this decision.
- **Recovery and dependencies:** Rollout requires schema upgrade before running the new collector. Existing history must survive upgrade. Recovery must preserve recorded charges and published runs; an incompatible binary rollback may require database recovery rather than undoing committed history.

## Standards and practice alignment

Matches the repository's [Market Categories slice](../wiki/architecture.md#market-categories-vertical-slice) and existing SQL-backed background coordination. Use the existing hosted-service pattern, not a second application service. No new external service or governance requirement is inferred.

## Open items and decision conditions

| Item | Affected work | Owner | Resolution evidence | State |
| --- | --- | --- | --- | --- |
| Lease and same-slot behavior under contention | Work Items 1 and 2 | Implementation and validation | Independent SQL contexts verify fencing, coordinated admission, and run/history behavior | Pending delivery verification |

## References and implementation binding

- [Research brief v10: mechanism](../copilot/001-market-categories-current-state/001-research-brief.md#recommended-mechanism) and [Research record](../copilot/001-market-categories-current-state/001-research-brief.md#research-record).
- **Associated Plan:** [Market category background collection, v2](../copilot/001-market-categories-current-state/001-implementation-plan.md). The Plan binds both named choices to Proposed ADR 001 v2 and owns delivery and acceptance.
- **Consumer convention:** Engineer selected `docs/adr/`, sequential three-digit IDs, and the Toolkit template. No special renderer was established.
