# ADR 008: Aspire 13.3.5 Support Line

## Record metadata

- **Status:** Accepted
- **Substantive version or snapshot:** 1
- **Authored:** 2026-12-31
- **Decision date:** 2026-12-31
- **Authors:** RPIR Plan coordinator
- **Decision participants and roles:** Repository engineer
- **Agreement evidence:** The engineer selected option 1: retain SqlClient 6.1.8 and replace Aspire 17.0.2 with a compatible published release. RPIR Implement recorded sign-off during the deliberate 2026-12-31 invocation of [Amended Implementation Plan v2](../copilot/003-dependency-and-security-upgrade/004-amended-implementation-plan.md) against this unchanged exact Proposed v1 snapshot.
- **Affected systems:** Aspire AppHost composition, SQL hosting, test hosting, Keycloak hosting, local startup, and Aspire/VSTest integration.

## Context and problem

Aspire 17.0.2 cannot be restored centrally with SqlClient 6.1.8 and the existing graph: `Aspire.Hosting.SqlServer 17.0.2` requires SqlClient 7.1.1, `Aspire.Hosting.Testing 17.0.2` requires Microsoft.Extensions.Http.Resilience 10.10.0, and AppHost packages require OTel 1.18.0. The versions selected for the original upgrade therefore create NU1109 conflicts.

## Decision and conditions

Use stable Aspire.Hosting 13.3.5 for AppHost, SQL Server and Testing. Use Keycloak hosting `13.3.5-preview.1.26270.6`. Remove `Aspire.Hosting.Dotnet`, which has no 13.3.5 package in the configured NuGet sources.

Keep SqlClient 6.1.8 in production and test graphs. The 13.3.5 SqlServer package requires only 6.1.4, while 13.3.5 Testing requires Microsoft.Extensions.Http.Resilience 10.5.0 or later. Restore, build, all test projects, SQL/Keycloak startup and seeded sign-in must pass. If this set fails, return to the engineer rather than changing the SQL support line or forcing the 17.0.x dependency graph.

## Alternatives and reasoning

| Option | Benefits | Trade-off and disposition |
| --- | --- | --- |
| Aspire 13.3.5 line | Uses a compatible SqlClient minimum and remains within a published Aspire release line. | Selected for assessment. It is older than 17.0.2 and requires runtime compatibility verification. |
| Aspire 17.0.0, 17.0.1 or 17.0.2 | Retains the intended newer Aspire patch line. | Not selected. Each inspected 17.0 package set requires SqlClient 7.1.1 and other higher minimums. |
| Raise SqlClient to 7.1.1 or 8.0 | Removes the NU1109 support-line conflict. | Not selected. The engineer retained SqlClient 6.1.8. |

## Consequences

The repository may restore a materially older Aspire package set while retaining the latest SQL support line. The local CLI, generated test entry point and Keycloak integration remain execution-dependent residual facts. A successful NuGet restore alone does not establish runtime compatibility.

## References and implementation binding

- [Amended implementation Plan v2](../copilot/003-dependency-and-security-upgrade/004-amended-implementation-plan.md)
- [Original implementation Plan v1](../copilot/003-dependency-and-security-upgrade/002-implementation-plan.md)
- [Interim implementation report v1](../copilot/003-dependency-and-security-upgrade/003-implementation-report.md)
- [Research brief v1](../copilot/003-dependency-and-security-upgrade/001-research-brief.md)
- [ADR 007: SqlClient support line](007-sqlclient-support-line.md)
- NuGet package evidence: Aspire.Hosting.SqlServer 13.3.5 requires Microsoft.Data.SqlClient 6.1.4; Aspire.Hosting.Testing 13.3.5 requires Microsoft.Extensions.Http.Resilience 10.5.0.
