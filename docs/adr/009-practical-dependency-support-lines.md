# ADR 009: Practical Dependency Support-Line Upgrades

## Record metadata

- **Status:** Accepted
- **Substantive version or snapshot:** 1
- **Authored:** 2027-01-01
- **Decision date:** 2027-01-01
- **Authors:** RPIR Plan coordinator
- **Decision participants and roles:** Repository engineer
- **Agreement evidence:** In response to the Plan coordinator's scope question on 2027-01-01, the engineer selected moving to the most up-to-date packages where practical, with no version fixed until an upgrade proves possible. Accepted through the 2027-01-01 deliberate RPIR Implement invocation for [Practical dependency and application upgrade, v1](../copilot/003-dependency-and-security-upgrade/008-implementation-plan.md), binding exact substantive snapshot 1 unchanged.
- **Affected systems:** Centrally managed NuGet dependencies, the .NET SDK and EF tooling, restore and build graphs, SQL and Aspire hosting, production and test projects, and CI validation that consumes those versions.

## Context and problem

Accepted [ADR 007](007-sqlclient-support-line.md) records SqlClient 6.1.8 with EF Core 10.0.16. Accepted [ADR 008](008-aspire-support-line.md) records Aspire 13.3.5 and its matching Keycloak package. Those decisions were made against earlier package and compatibility evidence. The new upgrade direction is to advance packages as far as current evidence makes practical, including evaluating newer SQL and Aspire support lines, without fixing candidate versions in advance.

The current package graph, advisory state, release availability, and runtime compatibility must be established during delivery. Restore success or a newer published version alone does not demonstrate a secure and working application.

## Decision and conditions

### AC-3: Select practical package upgrades from verified evidence

For the associated upgrade, assess every repository-managed NuGet dependency, the .NET SDK and relevant .NET tools against current release, support, dependency-graph, and advisory information. Prefer the most up-to-date suitable stable release. Evaluate interdependent packages together where their constraints require it.

No candidate version is fixed by this record. Retain a candidate only after its resolved graph restores without unresolved compatibility or downgrade problems, its relevant security findings are addressed, its Release build and appropriate automated/runtime checks pass, and the assembled result passes the final integrated validation in the associated Plan. A failed candidate is not selected merely because it is newer or restores. Continue with a practical alternative where available; otherwise retain the prior version, record the evidence and limitation, and keep any unresolved advisory visible for an engineer decision.

This decision replaces the prospective exact support-line selections in ADR 007 and ADR 008 for the associated upgrade when this snapshot is accepted. It does not rewrite either historical record. The existing Central Package Management and transitive-pinning decision in [ADR 006](006-central-package-management.md) remains in force, including its conditions for removing security pins.

This decision does not authorize changing the target framework major version, test-platform architecture, authentication contracts, database schema, deployment topology, or public API/UI behavior. A candidate requiring such a change needs separate evidence and an engineer decision before that change is selected.

## Alternatives and reasoning

| Option | Benefits | Trade-off and disposition |
| --- | --- | --- |
| Preserve the exact package lines in ADR 007 and ADR 008 | Avoids support-line changes and retains the prior compatibility assumptions. | Not selected for this upgrade direction. It could prevent practical security and dependency-graph improvements; the old records remain preserved as history. |
| Select the numerically newest published versions without behavior and security gates | Maximizes version numbers quickly. | Rejected. Availability or restore alone does not establish support, security, or application compatibility. |
| Select the most up-to-date practical candidate only after dependency, security, build, test, and runtime evidence | Advances packages where the application proves it can do so and preserves a reasoned path for candidates that fail. | Selected by the engineer for the associated upgrade. Exact versions remain open until the evidence is collected. |

## Consequences

The implementation must record the inventory assessed, candidate versions and resolved graphs, advisories and scanner coverage, focused and integrated test results, runtime evidence, and reasons a package did or did not advance. Focused success is progress, not final whole-solution acceptance. Unresolved or unavailable security evidence must not be described as a clean result.

## References and implementation binding

- [Research brief 007: Outcomes-focused dependency and security upgrade](../copilot/003-dependency-and-security-upgrade/007-research-brief.md)
- [ADR 006: Central Package Management](006-central-package-management.md)
- [ADR 007: SqlClient support line](007-sqlclient-support-line.md)
- [ADR 008: Aspire support line](008-aspire-support-line.md)
- **Associated Plan:** [Practical dependency and application upgrade, v1](../copilot/003-dependency-and-security-upgrade/008-implementation-plan.md). The Plan binds this Proposed snapshot and owns delivery and acceptance.
- **Consumer convention:** Sequential three-digit Markdown ADRs under `docs/adr/` using the established record structure; no special renderer.
