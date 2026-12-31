# Review report: Market category background collection

## Disposition and comparison

- **Review admission:** RPIR Review admitted the physical `Finalized` implementation report [001-implementation-report.md](001-implementation-report.md), versioned against [Plan v2](001-implementation-plan.md) and [Research brief v10](001-research-brief.md).
- **Disposition:** Remediation required.
- **Approved criteria and actual output:**
  - Plan v2 acceptance required transactional enqueue, read-only GET behavior, authorized preview and retry, complete or empty publication, environment fencing, allowance and window rules, removal of fixed provider totals, and assembled wiki validation.
  - The implementation report records all 30 Plan Step, Task and Work Item markers complete. The final candidate at `3d4bbb0e8c0c6df72a7a00a3289d1cd0b48f452d` implements the stated outcome; no correctness, authorization, or security defect was identified.
- **Implementation range and checkpoint evidence:**
  - Review covered the full relevant 105-path commit, principal source and tests, the implementation report, Plan v2, Research v10, and all four Accepted ADR postimages.
  - Plan `MC-LOCAL-1` set per-Work-Item checkpoints, with a combined checkpoint as the intended evidence-supported fallback after Work Item 1 and 2 gates could not become committed candidates and the overlapping files prevented isolated later commits.
  - The combined commit is `3d4bbb0e8c0c6df72a7a00a3289d1cd0b48f452d`, its parent is `7319074698e76d43c12895e5f341164bf2f5078d`, and the target commit is an ancestor of reviewed HEAD `5e046f665be280da209917de71294794561335ea`.
- **Planned-versus-actual boundary assessment:**
  - Work Item 1, 2 and 3 gates passed in the implementation evidence before the combined checkpoint.
  - Work Item 4 passed the assembled build and documentation structure review.
  - The Work Item 4 documentation result left one stale historical statement in the Research brief; it is a low-impact documentation correction, not an implementation failure.
- **Evidence and risks:**
  - Independent validation passed the Release build and all reported MarketCategor/Architecture selections.
  - Remaining operational limits are deployment-specific real allowance, Live behavior, category size and publication duration, as the Plan anticipated. These do not invalidate the synthetic or SQL validation performed.
- **Architectural choice coverage and ADR comparison:**
  - ADR 001 covers durable SQL, trigger provenance and publication fencing.
  - ADR 002 covers window, allowance and removal of fixed page/result totals.
  - ADR 003 covers preview, role authority and request status.
  - ADR 004 covers the applied environment and exclusion of IG Live enablement.
  - Each ADR is Accepted, has substantive version and decision metadata, and is linked to Plan v2. No architectural-choice gap or uncovered external dependency was found.

## Findings

### Medium - actionable - original-criteria correction

- **Location:** [Research brief, "How the data gets there"](001-research-brief.md#how-the-data-gets-there), line 21.
- **Evidence:** The paragraph says the gateway follows “up to 100 pages and 15,000 results,” while the delivered gateway and Plan remove both fixed limits: [IgMarketCategoryInstrumentsGateway.cs](../../../src/TNC.Trading.Platform.Infrastructure/Infrastructure/Integrations/Ig/IgMarketCategoryInstrumentsGateway.cs#L13-L17), [Plan v2 provider-page decision](001-implementation-plan.md#L23), and [Plan v2 provider page task](001-implementation-plan.md#L74).
- **Impact:** The Research brief presents superseded resource limits as current behavior. This can cause maintainers to reintroduce removed caps or misstate deployed behavior.
- **Smallest supported correction:** In Work Item 4 documentation scope, rewrite the numbered “How the data gets there” paragraph to describe provider paging without fixed totals, retaining the previous 100-page/15,000-result values only if explicitly labelled as historical pre-change behavior. Recheck internal links and the documentation structure.

## Validation

- **Performed — independent correctness review:** No source defect or uncovered acceptance gap found.
- **Performed — independent security review:** No security or least-privilege vulnerability found.
- **Performed — independent maintainability review:** One medium documentation drift finding found.
- **Performed — final assembled build:** `dotnet build TNC.Trading.Platform.slnx --configuration Release` passed with 0 errors and 20 `NU1903` package-advisory warnings.
- **Performed — project test selections:** 60 Application, 97 Infrastructure unit, 41 Infrastructure SQL, 16 API unit, 1 API integration, 39 Web unit, and 13 Architecture integration tests passed.
- **Performed — git evidence:** The worktree is clean; target commit and parent match the implementation report, and no lifecycle or ADR files are in the combined commit.
- **Unavailable — real deployed behavior:** Real IG allowance, Live operation, category size and deployed publication timing remain unobserved, as explicitly scoped in Plan v2 and the implementation report.

## Identity, lineage and next action

- **This Review:** Market category background collection; the first numbered Review report for Finalized implementation report `001-implementation-report.md`.
- **Direct predecessors:** [Implementation report](001-implementation-report.md), [Plan v2](001-implementation-plan.md), [Research brief v10](001-research-brief.md).
- **Record outcome:** Saved in the verified lifecycle folder and read back with direct same-folder lineage.
- **Next action:** For the supported original-criteria documentation correction, resume Implement manually under the original [Plan v2](001-implementation-plan.md) and link this Review. Update the stale Research paragraph, complete the relevant recheck, and create fresh implementation evidence and a Finalized report; then obtain fresh independent Review.
