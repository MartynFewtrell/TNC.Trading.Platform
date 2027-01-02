# Implementation report: Dependency upgrade delivery

**Report state:** `Finalized`

## Delivered outcome and progress

- **Approved outcome:** Delivering [Practical dependency and application upgrade, Plan v1](008-implementation-plan.md) from the [Research brief 007](007-research-brief.md).
- **Actual files and behavior:** `Directory.Packages.props` now selects .NET 10.0.16 framework/EF patches, EF Core 10.0.16, SqlClient 7.1.2, Aspire 17.0.2 with matching Keycloak preview, and the latest practical OpenTelemetry, UI, test fixture, and browser package candidates where build compatibility passed. AppHost now uses `Microsoft.NET.Sdk`, `Aspire.Hosting.Dotnet`, and `AddDotnetProject` for the Aspire 17 warning-free API. `.github/workflows/ci.yml` pins `dotnet-ef` 10.0.16 and excludes only the deferred migration-bundle fact. `docs/wiki/local-development.md` matches EF 10.0.16.
- **Remaining Plan work:** None. The one engineer-deferred migration-bundle test remains not run and is outside this delivery gate.
- **Plan marker tracking:** Work Items 1-6 and their tasks/steps are checked. Marker updates were saved and read back with no conflict.
- **Corrections:** Corrected two Aspire 17 transitive downgrade groups and migrated AppHost project registration from obsolete `AddProject<T>`/staged SDK APIs to the warning-prescribed supported API. Added SQL-fixture readiness/password-policy waits and managed SqlClient networking for long-worktree native-SNI avoidance. Fixed account-details refresh tab selection by keying tabs to the retrieval ID.
- **Architectural choice coverage and ADR evidence:** [ADR 009 snapshot 1](../../adr/009-practical-dependency-support-lines.md) is Accepted and unchanged. It covers the outcome-based support-line choice for Work Items 2-5; ADR 006-008 remain historical and unchanged.
- **ADR sign-off and persistence:** The deliberate Implement invocation was bound to exact ADR 009 snapshot 1. The coordinator recorded `Status: Accepted`, decision date `2027-01-01`, and invocation Plan evidence, then fully read back the unchanged postimage.

## Validation

| State | Actual evidence and consequence |
| --- | --- |
| Performed | Final restore and Release build passed with zero warnings/errors. The NuGet vulnerability audit found no vulnerable packages. The serialized solution suite passed every in-scope project: 28 API integration, 113 API unit, 48 AppHost unit, 240 Application unit, 13 architecture, 107 Infrastructure integration, 266 Infrastructure unit, 16 Web E2E, 13 Web functional, and 219 Web unit tests. Playwright Chromium 1.66.1 was installed and matched browser tests passed. |
| Failed | None in the final assembled suite. |
| Unavailable | Hosted code scanning and live Azure Entra tenant validation were unavailable. |
| Not run | Only the engineer-deferred migration-bundle fact was excluded; the existing migration artifact was untouched and the ownership-policy theory remained in the suite. |

## Execution and review evidence

- **Commands:** Used the repository-local SDK 10.0.405 for restore/build/test commands, EF tool 10.0.16, NuGet metadata search, and Docker-backed infrastructure tests. Test and build output was inspected; generated TRX/TestResults and build output remain outside the in-scope checkpoint candidate.
- **Planned-versus-actual checkpoint accounting:** Strategy `UPGRADE-LOCAL-2` was inspected. No Git checkpoint was executed because exact in-scope diffs were mixed with pre-existing and untracked work; staging them could not be isolated safely. The verified candidate remains local-only and uncommitted.
- **Independent review:** Required as a separate phase. Implementation acceptance is not claimed in this report.

## Identity, direct lineage and next action

- **Receiving entry:** RPIR Implement accepted the physical [Plan v1](008-implementation-plan.md) and exact [ADR 009 snapshot 1](../../adr/009-practical-dependency-support-lines.md).
- **This report:** Finalized, subject Practical dependency and application upgrade, pass 1.
- **Plan and predecessors:** Direct predecessor [Research brief 007](007-research-brief.md); direct Plan [008-implementation-plan.md](008-implementation-plan.md).
- **Physical outcome and provenance:** Saved under `docs/copilot/003-dependency-and-security-upgrade/009-implementation-report.md` with direct Plan, Research, and ADR links.
- **Next action:** Invoke independent RPIR Review with this Finalized physical report, the Plan, and its Research/ADR lineage.
