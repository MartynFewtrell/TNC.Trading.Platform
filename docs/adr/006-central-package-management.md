# ADR 006: Central Package Management

## Record metadata

- **Status:** Accepted
- **Substantive version or snapshot:** 1
- **Authored:** 2026-12-31
- **Decision date:** 2026-12-31
- **Authors:** RPIR Plan coordinator
- **Decision participants and roles:** Repository engineer; Research v1 records the engineer's selection.
- **Agreement evidence:** In Research v1, the engineer selected Central Package Management (option A) and confirmed the scope readback. RPIR Implement recorded sign-off during the deliberate 2026-12-31 invocation of [Implementation Plan v1](../copilot/003-dependency-and-security-upgrade/002-implementation-plan.md) against this unchanged exact Proposed v1 snapshot.
- **Affected systems:** NuGet restore for the solution's production and test projects, and the CI and local builds that consume that graph.

## Context and problem

Package versions are declared in individual project files. This works for direct references, but repeating versions makes it easy for production, the Aspire host, and test fixtures to drift. The current Aspire dependency graph resolves vulnerable versions of YamlDotNet and Microsoft.Bcl.Cryptography. Aspire 17.0.2 does not by itself resolve the YamlDotNet warning. The upgrade needs one place to manage direct versions and explicitly pin these transitive dependencies without suppressing vulnerability warnings.

## Decision and conditions

### AC-1: Central versions and transitive pins

Use root `Directory.Packages.props` with NuGet Central Package Management. First move version declarations without changing resolved packages, project references or asset metadata. Then enable central transitive pinning and pin YamlDotNet to `18.1.2` and Microsoft.Bcl.Cryptography to `10.0.16`. Keep normal NuGet auditing enabled and verify the resolved versions across the solution.

This is the engineer's selected direction. It governs Work Items 2 and 3 of the associated Plan and is the version-management constraint for package changes in Work Items 4 through 8. Aspire 17.0.3 is the trigger to reassess the pins, not proof they are redundant. Remove each pin in a later change only if the unpinned graph independently resolves a fixed version and passes audit and the full suite.

## Alternatives and reasoning

| Option | Benefits | Trade-off and disposition |
| --- | --- | --- |
| Root Central Package Management with transitive pinning | One version source for direct and transitive dependencies across the solution. | Selected. Converting the project declarations is a larger initial diff, and transitive pinning requires verifying the whole graph. |
| Direct overrides in each affected project | Smaller immediate change and no central configuration. | Not selected. Repeats security overrides and makes drift or missed test projects more likely. |

## Consequences

Contributors update central versions while projects continue to declare which packages they consume. Transitive pinning applies to more than the two security entries: any conflicting central version must be reconciled in the supported dependency graph, not bypassed with a warning suppression or ad hoc project exception. Keep the version-neutral conversion separately verifiable from the security updates; do not revert a fixed pin merely to make a later upgrade pass.

## References and implementation binding

- [NuGet Central Package Management and transitive pinning](https://learn.microsoft.com/nuget/consume-packages/central-package-management)
- [Research v1: evidence and AC-1](../copilot/003-dependency-and-security-upgrade/001-research-brief.md#adr-inputs-and-remaining-gaps)
- **Associated Plan:** [Dependency, Aspire and security upgrade, v1](../copilot/003-dependency-and-security-upgrade/002-implementation-plan.md). The Plan binds this Proposed snapshot and owns delivery and acceptance.
- **Consumer convention:** Sequential three-digit Markdown ADRs under `docs/adr/` using the Toolkit format; no special renderer.
