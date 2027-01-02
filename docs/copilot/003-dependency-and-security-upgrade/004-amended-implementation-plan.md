# Amended implementation plan: Dependency, Aspire and security upgrade

## Outcome and boundaries

**Acceptance.** Continue the original ten-work-item upgrade while preserving SqlClient `6.1.8`, EF Core `10.0.16`, and the existing SQL and authentication contracts. Work Item 3 must use an Aspire package set that restores with that SqlClient line and the existing OTel/resilience graph. No `NU19xx` warnings, no restore downgrade conflicts, and no build/test regressions are accepted.

**Engineer-confirmed amendment.** The engineer selected option 1: retain SqlClient `6.1.8` and replace Aspire `17.0.2` with a compatible published Aspire release. The amendment supersedes the 17.0.2 package selections in the original Plan v1; it does not authorize SqlClient 8.0, a test-platform migration, .NET 11, Aspire 17.1 or later, deployment, or identity contract changes.

**Selected Aspire support line.** Use stable Aspire.Hosting `13.3.5` for AppHost, SqlServer and Testing, and the matching Keycloak preview `13.3.5-preview.1.26270.6`. Remove `Aspire.Hosting.Dotnet` because no matching 13.3.5 package is published. This is the newest 13.3 stable candidate inspected against the NuGet graph and requires SqlClient `6.1.4`, not the incompatible `7.1.1` minimum exposed by 17.0.x.

**Dependency consequence.** Aspire 13.3.5 packages require Microsoft.Extensions.Http.Resilience `10.5.0` in Testing, while the original central entry is `10.1.0`. Work Item 5 may advance that package only within the compatible line needed by the selected Aspire set. OTel `1.15.3` is the exact candidate carried forward from the original graph; it remains subject to restore and build evidence.

## Exact Work Item 3 target

| Package | Target |
| --- | --- |
| Aspire.Hosting.AppHost | `13.3.5` |
| Aspire.Hosting.SqlServer | `13.3.5` |
| Aspire.Hosting.Testing | `13.3.5` |
| Aspire.Hosting.Keycloak | `13.3.5-preview.1.26270.6` |
| Aspire.Hosting.Dotnet | Remove; no 13.3.5 package is published |
| Microsoft.Data.SqlClient | `6.1.8` |
| Microsoft.Extensions.Http.Resilience | `10.5.0` minimum, or later only if restore evidence requires it |
| YamlDotNet | `18.1.2` |
| Microsoft.Bcl.Cryptography | `10.0.16` |
| OpenTelemetry exporter and hosting packages | `1.15.3` candidate; test the resolved graph without broadening the package batch |

The restore-first gate is exact: no NU1109, no NU19xx, no resolved SqlClient 7.x or 8.x, and no package downgrade warning. Record the resolved package graph before build/test changes. Proceed to build and the full suite only after that restore evidence passes.

## Architectural decision

Bind the Aspire support-line choice to [ADR 008, Aspire 13.3.5 support line](../../adr/008-aspire-support-line.md). Until that record is Accepted by a deliberate Implement invocation, its Proposed snapshot is planning evidence only. If 13.3.5 fails restore or runtime compatibility, stop dependent package changes and obtain a Plan amendment rather than raising SqlClient or adopting Aspire 17.0.2.

## Planned work

| Completion and ID | Intended result | Acceptance reference |
| --- | --- | --- |
| [x] Work Item 1 | Align the .NET SDK, runtime and CI selection. | [Original Plan v1, Work Item 1](002-implementation-plan.md#work-item-1-sdk-and-ci-alignment) |
| [x] Work Item 2 | Convert package declarations with resolved-version parity. | [Original Plan v1, Work Item 2](002-implementation-plan.md#work-item-2-central-versions-without-graph-changes) |
| [ ] Work Item 3 | Resolve advisories and align a compatible Aspire/Keycloak set. | This amendment and [ADR 008](../../adr/008-aspire-support-line.md) |
| [ ] Work Item 4 | Align Microsoft packages, EF tooling and SqlClient 6.1.8. | [ADR 007](../../adr/007-sqlclient-support-line.md) |
| [ ] Work Item 5 | Update compatible observability and service-connectivity dependencies. | Original package scope and the 13.3.5 restore graph |
| [ ] Work Item 6 | Upgrade test tooling without losing VSTest/TRX compatibility. | [Original Plan v1, Work Item 6](002-implementation-plan.md#work-item-6-test-sdk-runner-collector-and-browser-stack) |
| [ ] Work Item 7 | Upgrade Scalar 3 and preserve Development-only routes. | [Original Plan v1, Work Item 7](002-implementation-plan.md#work-item-7-scalar-3) |
| [ ] Work Item 8 | Upgrade Radzen 13 and preserve tab behavior. | [Original Plan v1, Work Item 8](002-implementation-plan.md#work-item-8-radzen-13) |
| [ ] Work Item 9 | Remove recipient and redirect data from three logs. | [Original Plan v1, Work Item 9](002-implementation-plan.md#work-item-9-defensive-log-remediation) |
| [ ] Work Item 10 | Update the wiki and verify the assembled upgrade. | [Original Plan v1, Work Item 10](002-implementation-plan.md#work-item-10-wiki-and-final-assembled-validation) |

## Work Item 3: Compatible Aspire and security pins

- [ ] **Task 3.1: Replace the incompatible 17.0.2 set and clear NuGet advisories.**
  1. [ ] **Step 3.1.1:** Set central Aspire 13.3.5 versions for `Aspire.Hosting.AppHost`, `Aspire.Hosting.SqlServer` and `Aspire.Hosting.Testing`; set `Aspire.Hosting.Keycloak` to `13.3.5-preview.1.26270.6`. Remove the central `Aspire.Hosting.Dotnet` entry and remove the project PackageReference to it.
  2. [ ] **Step 3.1.2:** Enable `CentralPackageTransitivePinningEnabled`, pin YamlDotNet `18.1.2` and Microsoft.Bcl.Cryptography `10.0.16`, and keep SqlClient `6.1.8` as the central production/test target.
  3. [ ] **Step 3.1.3:** Restore with NuGet audit. A restore is not permitted to pass with NU1109 downgrade errors or a transitive SqlClient 7.x/8.x resolution.
  4. [ ] **Step 3.1.4:** If restore succeeds, raise only dependencies required by the selected Aspire set and central graph. Microsoft.Extensions.Http.Resilience must not remain below `10.5.0` if Aspire Testing requires it. OTel and other Microsoft packages remain bounded to their first compatible published stable set.
  5. [ ] **Step 3.1.5:** Run the full-suite gate. Verify VSTest/TRX discovery and run an isolated AppHost check for SQL, API, Web and Keycloak sign-in.

**Depends on:** Work Items 1 and 2, ADR 007, and [ADR 008](../../adr/008-aspire-support-line.md).

**Exit gate:** A clean restore has no NU19xx and no NU1109 downgrade warnings; the resolved SqlClient line is 6.1.8, the Aspire set is 13.3.5 or the matching Keycloak preview, the full suite passes, and SQL/Keycloak runtime readiness succeeds.

**Hold rule:** If 13.3.5 cannot preserve the test-platform contract or restore the selected SqlClient line, stop Work Item 3 and obtain another Plan amendment. Do not raise SqlClient or change auth contracts to force restore.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the central package repair and any minimally coupled compatibility edits.

## Revised Work Item 4

- [ ] **Task 4.1: Align Microsoft 10.0.16 packages and SqlClient 6.1.8.**
  1. [ ] Set EF Core and `dotnet-ef` to `10.0.16`; set Microsoft.AspNetCore and applicable Microsoft.Extensions/Data Protection/System.Security packages to the latest compatible `10.0.x`.
  2. [ ] Set SqlClient `6.1.8` centrally and verify every production/test resolved graph uses it, including the Aspire 13.3.5 integration graph.
  3. [ ] Run migration, SQL round-trip, auth, and the full-suite gates.

**Exit gate:** No incompatible SqlClient major, no audit warnings, migration and SQL fixture checks pass, and every test project resolves 6.1.8.

## Validation and execution

Reuse the original full-suite gate, package graph inventory and short-drive requirement. Preserve TRXs and resolved graph for every attempt. Work Item 3 is the next recovery boundary after the failed 17.0.2 restore.

The 13.3.5 candidate is not approved as runtime-compatible merely by NuGet metadata. Restore, build, test discovery, Docker SQL/Keycloak startup, and seeded sign-in must be observed before the package set is accepted.

Work Items 5–10 retain the complete detailed scope, gates and checkpoints in [Original Plan v1](002-implementation-plan.md); this amendment changes only the Aspire support-line and SqlClient-preservation constraints. No later package batch may raise SqlClient or migrate the test platform to make the restore pass.

## Local Git checkpoint strategy

Continue `UPGRADE-LOCAL-1` for this amendment. The first eligible checkpoint is after the successful Work Item 3 gate; it covers only the 13.3.5 package set, the fixed security pins, and narrowly coupled compatibility repairs. Exclude the Plan, markers, ADRs, report, generated artifacts and unrelated files.

## Identity and lineage

- **Subject and version:** Dependency, Aspire and security upgrade, amended implementation Plan v2.
- **Physical output:** `docs/copilot/003-dependency-and-security-upgrade/004-amended-implementation-plan.md`.
- **Direct predecessors:** [Original implementation Plan v1](002-implementation-plan.md), [Interim implementation report v1](003-implementation-report.md), [Research brief v1](001-research-brief.md).
- **Engineer decision:** Retain SqlClient 6.1.8 and replace Aspire 17.0.2 with a compatible published release.
- **NuGet evidence:** Aspire 13.3.5 SqlServer requires SqlClient 6.1.4; 17.0.0, 17.0.1 and 17.0.2 require SqlClient 7.1.1. Aspire 13.3.5 Testing requires Microsoft.Extensions.Http.Resilience 10.5.0.
- **Next manual action:** Independently assess this saved Plan v2, then deliberately invoke RPIR Implement with the physical Plan v2 and its exact Proposed [ADR 008](../../adr/008-aspire-support-line.md) snapshot.
