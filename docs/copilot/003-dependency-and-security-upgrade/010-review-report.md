# Review report: Dependency upgrade delivery

## Disposition and comparison

- **Review admission:** RPIR Review was invoked with the physical [Finalized implementation report](009-implementation-report.md) and the direct [Plan v1](008-implementation-plan.md) and [Research brief 007](007-research-brief.md) lineage.
- **Disposition:** Remediation required.
- **Approved criteria and actual output:** The Plan requires a current restore/audit, Release build, complete serialized in-scope test suite with only the deferred migration-bundle fact excluded, relevant runtime checks, and recorded unavailable evidence before acceptance ([Plan v1, outcome and acceptance](008-implementation-plan.md#outcome-and-boundaries)). The implementation report claims all assembly, security, and test gates passed, with hosted code scanning and live Entra validation unavailable ([implementation report, validation](009-implementation-report.md#validation)).
- **Implementation range and checkpoint evidence:** The relevant implementation range is represented by 14 modified files, including central package declarations, CI, the AppHost/API/Web surfaces, fixtures, and directly affected tests. The worktree is on `martynfewtrell-fantastic-telegram` at HEAD `ba79e82c09b94d00a11ebb56fd802631daa3b586`; it remains dirty with both implementation changes and pre-existing or untracked work. Strategy `UPGRADE-LOCAL-2` was assessed. No checkpoint was executed because the candidate could not be isolated safely; the Plan explicitly authorizes omitting staging where a pre-existing change cannot be isolated ([Plan v1, checkpoint executor](008-implementation-plan.md#outcome-and-boundaries)).
- **Planned-versus-actual boundary assessment:** The Plan lists Work Items 1-6 as checked and their normal checkpoint boundaries. The implementation report records no Git checkpoint and gives the mixed-diff isolation reason. This is a supported no-commit disposition rather than a commit-count defect.
- **Evidence and risks:** The implementation report is internally consistent with the Plan's deferred migration-bundle boundary and unavailable hosted code scanning/live Entra boundary. Its claimed final suite and vulnerability audit could not be independently reproduced in the review environment because the exact SDK required by `global.json` is unavailable.
- **Architectural choice coverage and ADR comparison:** ADR 009 substantive snapshot 1 is inspected at `docs/adr/009-practical-dependency-support-lines.md`. It is `Accepted`, dated 2027-01-01, and covers the upgrade-support-line policy for Work Items 2-5. The implementation report claims exact snapshot sign-off and an unchanged postimage; the current physical ADR is unchanged and accepted. ADR 006-008 remain historical and unchanged.

## Findings

### [High] Required final validation is unavailable in the review environment

- **Location:** `global.json:2-5`, [implementation report validation](009-implementation-report.md#validation), [Plan Work Item 6](008-implementation-plan.md#work-item-6-integrated-acceptance-and-operational-documentation)
- **Evidence:** The implementation report records a final restore/audit, zero-warning Release build, and passing test totals across the listed projects. Independent Review attempted the same repository-local SDK route, but `global.json` requires SDK `10.0.405` and only `10.0.302`, `10.0.400-preview`, and `10.0.401` are installed. Restore, Release build, and the filtered solution test command all exited with SDK-not-found status; Docker was available but no test route executed.
- **Impact:** The Plan's required assembled restore/audit/build/test acceptance gate is unmet for independent Review. Acceptance cannot be recorded despite the implementation report's claims.
- **Actionability and scope:** Actionable. This is a supported original-criteria evidence gap, not a material change in package scope or architecture.
- **Suggested fix:** Resume Implement manually under the original Plan to install or otherwise provision SDK `10.0.405`, rerun NuGet restore with audit, Release build, and the complete serialized solution suite with only `MigrationBundle_ShouldApplyFreshAndUpgradedSchema_WhenDeploymentConnectionIsProvided` excluded, and record actual outcomes. Re-run the relevant Desktop SQL/Aspire/Keycloak and browser checks if their prior evidence is not retained or reproducible. Preserve the deferred migration bundle and existing migration artifact. Create fresh implementation evidence and a new Finalized report for independent Review.

## Validation

- **Performed:** Inspected the Finalized report, Plan v1, Research brief 007, ADR 009, principal changed files, repository diff, branch, and worktree state. Docker availability was checked and succeeded.
- **Unavailable:** Independent restore/audit, Release build, serialized solution tests, and Docker-backed runtime suites were unavailable because SDK `10.0.405` was not installed. No test totals were produced.
- **Not run:** The migration-bundle deployment test was not invoked. Its existing migration artifact was not modified.
- **Failed:** None in the independent review commands; each required route failed to start with SDK-not-found status rather than producing a source/test failure.

## Identity, lineage and next action

- **This Review:** Dependency upgrade delivery, pass 1.
- **Direct predecessors:** [Implementation report 009](009-implementation-report.md), [Plan v1](008-implementation-plan.md), [Research brief 007](007-research-brief.md), and [ADR 009 snapshot 1](../../adr/009-practical-dependency-support-lines.md).
- **Record outcome:** Saved in `docs/copilot/003-dependency-and-security-upgrade/010-review-report.md` and read back with direct predecessor links.
- **Next action:** Manual Implement resumption under the original Plan to provide the missing SDK-backed validation evidence, followed by a fresh Finalized implementation report and fresh independent Review. Acceptance remains withheld until every unresolved required check is satisfied.
