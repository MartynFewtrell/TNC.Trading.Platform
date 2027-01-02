# Implementation plan: Package compatibility and forward upgrade

## Outcome and boundaries

**Acceptance.** Advance package versions only through restore-verified, build-verified compatible groups. Every group must retain VSTest/TRX test discovery, `net10.0`, local Keycloak-in-Aspire, Azure Entra ID, existing SQL/authentication behavior, and the repository's UI/API contracts. Audit findings must be resolved or explicitly escalated; no `NU19xx`, restore downgrade, or package-conflict warning is normalized into a pass.

**Engineer-confirmed scope correction.** The prior exact-version plans were too specific. This Plan owns a compatibility-first process and allows the newest compatible stable versions to be selected from measured evidence. No package target is assumed to be final until its resolved graph, Release build, full suite, and relevant runtime/manual check pass.

**Preserved provisional SQL line.** Keep Microsoft.Data.SqlClient `6.1.8` and EF Core `10.0.16` as the initial production/test line. If no compatible package set preserves it, stop only the affected batch and present the evidence and alternatives. Do not silently adopt SqlClient 7.x or 8.x.

**Excluded.** .NET 11, Aspire 17.1 or later, Microsoft 11.x, Dependabot enablement, test-platform migration, identity/auth contract changes, SQL schema changes, live provider calls, deployment, and UI redesign.

## Candidate selection rule

Implement may prepare a bounded candidate, resolve its package graph, and retain it only when all conditions pass:

1. Restore succeeds with no NU1109/NU1605/NU1701 or downgrade.
2. NuGet audit has no unresolved NU19xx finding attributable to the candidate.
3. The resolved graph preserves SqlClient 6.1.8 unless an engineer decision explicitly changes that line.
4. Release build succeeds.
5. The full ten-project suite passes with unchanged VSTest/TRX identity.
6. The relevant runtime check passes: SQL fixture, Aspire startup, Scalar route, Radzen theme/tab behavior, or Playwright browser stack.
7. The existing local auth suites and seeded Keycloak sign-in preserve Azure Entra/local OIDC behavior and protected-page access. Live provider calls are excluded.

No candidate is a final selection merely because it restores or builds.

## Candidate matrix

| Area | Candidate versions | Selection rule |
| --- | --- | --- |
| Microsoft 10.0 line | EF Core, ASP.NET Core, Data Protection and Microsoft.Extensions `10.0.16` where published | Select the latest compatible `10.0.x` stable set. EF Core, tooling and SqlClient remain coupled. |
| SqlClient | Initial `6.1.8`; `7.x` or `8.x` only by material decision | Preserve 6.1.8 through all independent candidates. |
| Security pins | YamlDotNet `18.1.2`; Microsoft.Bcl.Cryptography `10.0.16` | Retain while compatible; remove only after an unpinned fixed graph passes audit and the full gate. |
| Aspire | Explore `13.3.5`, `13.6.5`, and `17.0.2` package dependencies separately | Prefer the newest stable set that preserves SqlClient and clears Aspire advisories. A 13.6.5+/17.0.2 SqlClient minimum requires a separate engineer decision. |
| Aspire Keycloak | Match the selected stable Aspire package line | No prerelease is selected until the matching stable line and runtime are established. |
| Resilience/ServiceDiscovery | Latest compatible `10.x` stable; not 11.x | Align with the selected Aspire and Microsoft 10 graph. |
| OTel | Latest compatible `1.22.0` stable family or the first published set that restores cleanly | Keep exporter, hosting and instrumentation packages on the same line. |
| Azure.Identity | Latest compatible `1.x` stable such as `1.21.0` | Align only where a coupled package minimum requires it. |
| Testcontainers.MsSql | Latest published `4.x` stable such as `4.17.0` | Preserve the existing SQL fixture and image behavior. |
| Test tooling | Microsoft.NET.Test.Sdk `18.13.0`, runner `4.0.2`, coverlet `10.1.1`, xUnit `2.9.3` | Retain VSTest and TRX; hold migration to another test platform. |
| UI/test stack | bUnit `2.16.3` + AngleSharp `1.11.4`; Playwright pair `1.66.1`; Scalar `3.6.0`; Radzen `13.9.0` | Upgrade in named coupled pairs and validate behavior. |

The version table is evidence guidance, not an implementation commitment. Implement must inspect the actual NuGet resolution and retain only measured compatible versions.

## Work items

### Work Item 1: SDK and CI alignment

- [x] Existing baseline and SDK 10.0.405/10.0.16 work completed and committed.
- Preserve `global.json`, all five CI setup-dotnet steps, and the existing EF tool pin until the EF batch.

**Exit gate:** Baseline and edited SDK revisions pass the full suite.

### Work Item 2: Central Package Management

- [x] Existing version-neutral central conversion completed and committed.
- Preserve `Directory.Packages.props` and transitive pinning as the graph owner.

**Exit gate:** The resolved graph remains parity-equivalent; no package-version intent has been changed by conversion alone.

### Work Item 3: Security and independent package compatibility

- [ ] **Task 3.1: Establish the fixed security baseline.**
  1. [x] Pin YamlDotNet `18.1.2` and Microsoft.Bcl.Cryptography `10.0.16`.
  2. [x] Restore and audit all projects. If advisories remain, identify each fixed version and package owner.
  3. [ ] Run the full suite.

- [ ] **Task 3.2: Advance independent compatible packages.**
  1. [ ] Evaluate Azure.Identity, Testcontainers.MsSql, OTel and Resilience/ServiceDiscovery in small graph batches.
  2. [ ] Retain only versions that restore with no NU1109/NU19xx/downgrade and preserve SQL/auth behavior.
  3. [ ] Run the full suite after each Work Item 3 batch.

**Checkpoint:** `UPGRADE-LOCAL-1` after the full Work Item 3 gate and before Work Item 4.

**Hold rule:** A package finding that would require SqlClient 7.x/8.x or an authentication/SQL contract change is not implemented. Record the graph and ask for a material decision.

### Work Item 4: EF Core, tooling and the provisional SqlClient line

- [ ] Align EF Core/ASP.NET Core/Microsoft 10.0.16 packages and `dotnet-ef`.
- [ ] Verify SqlClient `6.1.8` in every production/test consumer.
- [ ] Run migration, SQL round-trip, auth and full-suite gates.

**Hold rule:** If EF Core or Aspire tooling exposes a hard 7.x/8.x requirement, stop affected upgrades and present an engineer decision rather than raising the line silently.

**Checkpoint:** `UPGRADE-LOCAL-1` after the EF/SqlClient gate and migration/SQL/auth suite evidence.

### Work Item 5: Aspire compatibility matrix

- [ ] Compare candidate graphs for 13.3.5, 13.6.5 and 17.0.2 against:
  - SqlClient requirement
  - Resilience and OTel minima
  - Aspire advisory status
  - Keycloak preview compatibility
  - VSTest/TRX test entry behavior
  - SQL, API, Web and seeded sign-in startup
- [ ] Select no support line from restore success alone; require the complete Work Item 5 gate.

**Hold rule:** 13.6.5+ or 17.0.2 packages that require SqlClient 7.x/8.x need a separate amended Plan and ADR decision.

**Checkpoint:** `UPGRADE-LOCAL-1` after the complete Aspire matrix gate, including seeded sign-in and test discovery.

### Work Item 6: Test tooling

- [ ] Upgrade Microsoft.NET.Test.Sdk, xunit.runner.visualstudio and coverlet as one candidate set.
- [ ] Upgrade bUnit/AngleSharp and Playwright pairs in separate batches.
- [ ] Reinstall Chromium and retain VSTest/TRX and coverage evidence.

**Checkpoint:** `UPGRADE-LOCAL-1` after each coherent test-tool batch passes the full suite and browser coverage gate.

### Work Item 7: Scalar and Radzen

- [ ] Advance Scalar to a compatible 3.x stable and verify Development-only routes.
- [ ] Advance Radzen to a compatible 13.x stable and verify tab behavior and both themes.

**Checkpoint:** `UPGRADE-LOCAL-1` after the combined UI/API gate passes its build, suite and Development/manual checks.

### Work Item 8: Defensive log remediation

- [ ] Remediate recipient and redirect log sites with the existing redaction/outcome patterns.
- [ ] Run focused synthetic tests and the full suite.

**Checkpoint:** `UPGRADE-LOCAL-1` after the log remediation and full-suite gate.

### Work Item 9: Wiki and final verification

- [ ] Update local-development and testing wiki for the measured package graph and supported workflow.
- [ ] Run the full suite, Release build, restore/audit, runtime and UI checks.
- [ ] Record CodeQL re-analysis separately.

**Checkpoint:** `UPGRADE-LOCAL-1` after the final assembled gate and directly related wiki changes.

## Architectural decision coverage

- [ADR 006 AC-1](../../adr/006-central-package-management.md#ac-1-central-versions-and-transitive-pins): central package management remains applicable.
- [ADR 007 AC-2](../../adr/007-sqlclient-support-line.md#ac-2-align-production-and-test-sqlclient): provisional SqlClient 6.1.8 remains applicable until a separate engineer decision changes it.
- [ADR 008](../../adr/008-aspire-support-line.md): remains Accepted in its historical record, but it is historical evidence only and does not bind the package matrix. Its 13.3.5 candidate failed the required audit gate.
- No new package-specific ADR is required until an actual support line or public runtime contract is selected. Test platform, SqlClient, auth or Aspire support-line changes require a separate engineer decision and amended ADR coverage.

## Validation

Run the original full-suite gate after every work item and after any package batch that changes direct or transitive dependencies. Preserve fresh TRXs, resolved graphs and audit output.

At every package candidate, pass restore/audit, Release build and relevant runtime checks. Explain any tooling-only coverage denominator changes. Do not close hosted CodeQL alerts without re-analysis.

## Checkpoints

Continue `UPGRADE-LOCAL-1`. Commit only a validated, coherent package batch after its full item gate. Exclude this Plan, ADRs, reports, generated artifacts and unrelated changes.

## Identity and lineage

- **Subject and version:** Package compatibility and forward upgrade, Plan v3.
- **Physical output:** `docs/copilot/003-dependency-and-security-upgrade/005-package-compatibility-plan.md`.
- **Direct predecessors:** [Interim implementation report v1](003-implementation-report.md), [Amended implementation Plan v2](004-amended-implementation-plan.md), [Original Plan v1](002-implementation-plan.md), [Research brief v1](001-research-brief.md).
- **Engineer decision:** Remove exact-version Plan certainty. Advance packages through measured compatibility, retain SqlClient 6.1.8 initially, and escalate support-line or auth changes rather than selecting them silently.
- **Receiving entry:** The next action is a deliberate RPIR Implement request with this exact physical Plan v3. Implementation sign-off is required for each new exact Proposed ADR snapshot only if the Plan identifies one; no package target is automatically Approved by this Plan.
