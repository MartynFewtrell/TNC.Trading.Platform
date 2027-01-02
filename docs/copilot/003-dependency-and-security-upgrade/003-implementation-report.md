# Implementation report: Dependency, Aspire and security upgrade

**Report state:** `Interim`

## Delivered outcome and progress

- **Approved outcome:** [Dependency, Aspire and security upgrade Plan v1](002-implementation-plan.md), with the deliberate RPIR Implement invocation and [ADR 006](../../adr/006-central-package-management.md) and [ADR 007](../../adr/007-sqlclient-support-line.md) exact v1 bindings.
- **Actual files and behavior:** Work Items 1 and 2 are delivered and committed. Work Item 1 added SDK 10.0.405 and made all five setup-dotnet steps consume `global.json`. Work Item 2 added root `Directory.Packages.props` and moved existing package declarations to central versions without transitive pinning. Work Item 3 applied an unverified 13.3.5 candidate and Azure.Identity 1.21.0 to the central file and removed Aspire.Hosting.Dotnet from the AppHost project; no Work Item 3 gate passed.
- **Remaining Plan work:** Work Item 3 and all subsequent work items remain incomplete.
  - Work Item 3 is held by the Aspire support-line decision. Aspire 17.0.2 requires Microsoft.Data.SqlClient 7.1.1 and is incompatible with the [ADR 007](../../adr/007-sqlclient-support-line.md#ac-2-align-production-and-test-sqlclient) SqlClient 6.1.8 line.
  - The Plan v2 recovery candidate, Aspire 13.3.5, restores and resolves SqlClient 6.1.8, but it fails the required audit gate: GHSA-f7vh-h5g3-7jrh affects Aspire.Hosting/AppHost below 13.6.5. 13.6.5 requires SqlClient 7.0.2 or later, so it is outside the engineer-selected 6.1.8 line.
  - MessagePack 2.5.192 remains vulnerable under the 13.3.5 graph. No fixed in-range package set was established. No build or test gate is authorized.
- **Plan marker tracking:** Work Items 1 and 2 and their constituent Steps and Tasks are checked in [Plan v1](002-implementation-plan.md). Work Item 3 is unchecked. The restore diagnosis was saved in the implementation evidence but did not pass.
- **Corrections:** The initial long-worktree-path SQL native-loading failure was resolved with short drive `T:`. The Work Item 1 and 2 full suites then passed; no source regression was found.
- **Architectural choice coverage and ADR evidence:** [ADR 006](../../adr/006-central-package-management.md) is Accepted for central package management and transitive pinning. [ADR 007](../../adr/007-sqlclient-support-line.md) is Accepted for SqlClient 6.1.8. [ADR 008](../../adr/008-aspire-support-line.md) is Accepted for an Aspire 13.3.5 candidate, but runtime package evidence disproves an audit-clean successful gate, so the support-line choice is not implementation-complete.
- **ADR sign-off and persistence:** The original Implement invocation recorded Accepted, the decision date, and agreement evidence for the unchanged exact Proposed v1 snapshots of ADR 006 and ADR 007. The Plan v2 Implement invocation recorded unchanged Accepted metadata for ADR 008 after full readback.

## Validation

| State | Actual evidence and consequence |
| --- | --- |
| Performed | Work Item 1: SDK 10.0.405 and runtime 10.0.16 observed; 10 assemblies passed with 1,064 tests and zero failures. Work Item 2: 10 assemblies passed with 1,064 tests and zero failures. The 13.3.5 restore resolved without NU1109 and kept SqlClient 6.1.8. |
| Failed | Work Item 3 restore/audit: 17.0.2 failed NU1109; 13.3.5 restored but failed the strict NU19xx audit gate for Aspire.Hosting/AppHost and MessagePack. GHSA-f7vh-h5g3-7jrh is fixed only in Aspire 13.6.5 or later, outside the retained SqlClient line. Build and full-suite gate did not run. |
| Unavailable | Work Item 3 runtime/AppHost sign-in check, because restore is currently blocked. |
| Not run | Remaining Work Items 4-10, wiki updates, and final Scalar/Radzen/runtime checks. |

## Execution and review evidence

- **Commands:** SDK 10.0.405 restore/build/test commands ran from short drive `T:` with the worktree root. Work Item 3 restore failed with NU1109; no build or test gate was attempted after it failed.
- **Planned-versus-actual checkpoint accounting:** Work Item 1 committed as `4a1a38601b4f11e96be71e1ced2dcf842312807d` with global.json and CI only. Work Item 2 committed as `ba79e82c09b94d00a11ebb56fd802631daa3b586` with `Directory.Packages.props` and 15 project declaration conversions only. Work Item 3 has no checkpoint because restore failed and the package change is unresolved.
- **Independent review:** Not applicable while this is an Interim report.

## Identity, direct lineage and next action

- **Receiving entry:** Verified RPIR Implement role; deliberate natural-language invocation with the physical [Plan v1](002-implementation-plan.md) and [Research v1](001-research-brief.md).
- **This report:** Implementation report for the Dependency, Aspire and security upgrade, first working report v1, `docs/copilot/003-dependency-and-security-upgrade/003-implementation-report.md`.
- **Plan and predecessors:** [Plan v1](002-implementation-plan.md) directly references [Research v1](001-research-brief.md).
- **Physical outcome and provenance:** Saved and read back under the inspected `003-dependency-and-security-upgrade` lifecycle folder.
- **Next action:** A material decision is required to amend the scope: either retain SqlClient 6.1.8 and select a different compatible/fixed Aspire mechanism, or change the SQL support line. No further implementation source or package changes are authorized until the engineer approves an amended Plan and ADR coverage.
