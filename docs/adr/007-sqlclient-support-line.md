# ADR 007: SqlClient support line

## Record metadata

- **Status:** Accepted
- **Substantive version or snapshot:** 1
- **Authored:** 2026-12-31
- **Decision date:** 2026-12-31
- **Authors:** RPIR Plan coordinator
- **Decision participants and roles:** Repository engineer; Research v1 records the engineer's selection.
- **Agreement evidence:** In Research v1, the engineer chose Microsoft.Data.SqlClient 6.1.8 throughout over 8.0, after reviewing the EF Core provider dependency. RPIR Implement recorded sign-off during the deliberate 2026-12-31 invocation of [Implementation Plan v1](../copilot/003-dependency-and-security-upgrade/002-implementation-plan.md) against this unchanged exact Proposed v1 snapshot.
- **Affected systems:** EF Core SQL Server provider, application and AppHost SQL connectivity, migration tooling, and SQL-backed test fixtures.
- **Related decision:** [ADR 006: Central Package Management](006-central-package-management.md) governs where the version is declared, not which SqlClient line is supported.

## Context and problem

The application receives Microsoft.Data.SqlClient transitively through EF Core's SQL Server provider. The Infrastructure integration tests also reference it directly, at 6.1.7 before the upgrade. EF Core SqlServer 10.0.16 depends on SqlClient 6.1.8. Choosing a different major version in the application would introduce connection and authentication compatibility risks; choosing one only in tests would make SQL tests less representative of production.

## Decision and conditions

### AC-2: Align production and test SqlClient

Use Microsoft.Data.SqlClient `6.1.8` in the resolved production and test graphs wherever SqlClient is consumed. Align EF Core packages and the `dotnet-ef` tool to `10.0.16` in the same Work Item. Keep the existing dependency paths: move the integration tests' direct version to the central entry and do not add a direct production dependency merely to enforce parity.

This is the engineer's selected direction. Work Item 4 must verify the resolved graphs, SQL connection behavior and migration bundle against this line. Any later dependency upgrade in Work Items 5 or 6 must preserve 6.1.8. A required move to a different support line, provider major or authentication contract needs a new engineer decision.

## Alternatives and reasoning

| Option | Benefits | Trade-off and disposition |
| --- | --- | --- |
| Use 6.1.8 throughout | Matches the EF Core 10.0.16 provider dependency and gives production and tests the same client. | Selected. Defers features and behavioral changes in 8.0. |
| Use 8.0 throughout | Adopts the latest major and its new capabilities. | Not selected. Research did not establish support with EF Core 10; defaults and Entra authentication packaging change. |
| Use 8.0 in tests only | Allows test-only adoption without changing the product dependency directly. | Not selected. The SQL-backed suite would test a different client from production. |

## Consequences

Keep the current authentication and connection semantics and verify SQL persistence, migrations and reruns with the existing fixtures. Review resolved versions after related upgrades; a successful compile alone does not demonstrate that test and production clients still match.

## References and implementation binding

- [EF Core SqlServer 10.0.16 package dependency specification](https://api.nuget.org/v3-flatcontainer/microsoft.entityframeworkcore.sqlserver/10.0.16/microsoft.entityframeworkcore.sqlserver.nuspec)
- [Research v1: evidence and AC-2](../copilot/003-dependency-and-security-upgrade/001-research-brief.md#adr-inputs-and-remaining-gaps)
- **Associated Plan:** [Dependency, Aspire and security upgrade, v1](../copilot/003-dependency-and-security-upgrade/002-implementation-plan.md). The Plan binds this Proposed snapshot and owns delivery and acceptance.
- **Consumer convention:** Sequential three-digit Markdown ADRs under `docs/adr/` using the Toolkit format; no special renderer.
