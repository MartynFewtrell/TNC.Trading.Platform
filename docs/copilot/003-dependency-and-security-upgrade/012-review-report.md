# Review report: Dependency upgrade validation remediation

## Disposition and comparison

- **Review admission:** RPIR Review was invoked with the physical Finalized [implementation report 011](011-implementation-report.md) and the direct [Plan v1](008-implementation-plan.md), [Research brief 007](007-research-brief.md), and [Review report 010](010-review-report.md) lineage.
- **Disposition:** Remediation required.
- **Approved criteria and actual output:**
  - Plan v1 requires final restore/audit, zero-warning Release build, the complete serialized in-scope suite with only the deferred migration-bundle fact excluded, relevant Desktop SQL/Aspire/Keycloak and browser runtime checks, and explicit unavailable evidence ([Plan v1, outcome and boundaries](008-implementation-plan.md#outcome-and-boundaries)).
  - Report 011 documents the repository-local SDK 10.0.405, restore, no-vulnerable-package audit, zero-warning Release build, Docker-backed infrastructure availability, and the complete serialized suite with 1,063 passing tests ([implementation report 011, validation](011-implementation-report.md#validation)).
  - Review 010's original finding is resolved: SDK 10.0.405 is present locally and independent restore, audit, Release build, and the filtered serialized suite all pass.
- **Implementation range and checkpoint evidence:** Pass 2 changed no product or test source. The implementation range remains the 14 modified files already covered by report 009 and plan v1. The worktree remains dirty and report 011 records no commit eligible for pass 2.
- **Planned-versus-actual boundary assessment:** Strategy `UPGRADE-LOCAL-2` is no-commit eligible for pass 2 because no source change was made. Report 011 identifies no staging or commit boundary and does not clean or stage unrelated work. This is a supported no-commit disposition.
- **Evidence and risks:** Independent validation confirms the assembly, security, and test gate previously unavailable in Review 010. However, Report 011 does not retain or record separate Desktop SQL startup-migration, Aspire startup, or seeded local Keycloak sign-in evidence. The Plan separately requires relevant current runtime checks and explicitly distinguishes local Keycloak from Azure Entra.
- **Architectural choice coverage and ADR comparison:** ADR 009 snapshot 1 remains Accepted and unchanged. It covers the outcome-based package support-line policy for Work Items 2-5; no pass-2 architectural change occurred and the historical ADR 006-008 records remain unchanged.

## Findings

### [High] Required Desktop runtime evidence remains unavailable or unrecorded

- **Location:** [Plan v1, outcome and boundaries](008-implementation-plan.md#outcome-and-boundaries), [Plan Work Item 6](008-implementation-plan.md#work-item-6-integrated-acceptance-and-operational-documentation), [implementation report 011, validation](011-implementation-report.md#validation)
- **Evidence:** Independent restore, audit, Release build, and the serialized suite pass. Report 011 does record Docker-backed infrastructure and browser/API suites, but it gives no separate observed result for Desktop SQL startup migration, Aspire startup, or seeded local Keycloak sign-in. The report instead records only hosted-code-scanning and Azure Entra checks as unavailable.
- **Impact:** The Plan's runtime acceptance is not fully evidenced. Acceptance cannot be recorded because the relevant runtime checks remain unverified even though the SDK-backed assembly and test gate is resolved.
- **Actionability and scope:** Actionable, but limited to original-criteria runtime evidence. It is not a new package or architecture requirement.
- **Suggested fix:** Under the original Plan, rerun or retain reproducible evidence for relevant current Desktop SQL startup-migration, Aspire startup, and seeded local Keycloak sign-in; separately record whether Azure Entra remains unavailable. Keep the deferred migration-bundle fact excluded and the migration artifact untouched. Create a fresh Finalized implementation report and invoke fresh independent Review.

## Validation

- **Performed:** Verified the physical report, Plan, Research, Review 010, ADR 009, and pass-2 worktree state. The repository-local SDK 10.0.405 was present. Independent restore and transitive vulnerability audit passed with no vulnerable packages. A Release solution build passed with 0 warnings and 0 errors. The serialized solution suite passed 28 API integration, 113 API unit, 48 AppHost unit, 240 Application unit, 13 architecture, 107 Infrastructure integration, 266 Infrastructure unit, 16 Web E2E, 13 Web functional, and 219 Web unit tests with the migration-bundle fact excluded.
- **Failed:** None. The first pass-2 infrastructure-suite attempt reported transient SQL SA initialization failures, but the targeted rerun, complete infrastructure project rerun, and final serialized suite passed.
- **Unavailable:** Hosted code-scanning and live Azure Entra tenant validation. Separate Desktop SQL startup-migration, Aspire startup, and local Keycloak sign-in results are unavailable or not recorded.
- **Not run:** The engineer-deferred migration-bundle deployment fact was not invoked and the existing migration artifact was not altered.

## Identity, lineage and next action

- **This Review:** Dependency upgrade validation remediation, pass 2.
- **Direct predecessors:** [Implementation report 011](011-implementation-report.md), [Review report 010](010-review-report.md), [Plan v1](008-implementation-plan.md), [Research brief 007](007-research-brief.md), and [ADR 009 snapshot 1](../../adr/009-practical-dependency-support-lines.md).
- **Record outcome:** Saved in `docs/copilot/003-dependency-and-security-upgrade/012-review-report.md` and read back with direct predecessor links.
- **Next action:** Manual Implement resumption under the original Plan for the remaining runtime-evidence criterion, followed by a fresh Finalized implementation report and fresh independent Review. Acceptance remains withheld until the runtime evidence is provided or the affected check is legitimately unavailable and dispositioned under the Plan.
