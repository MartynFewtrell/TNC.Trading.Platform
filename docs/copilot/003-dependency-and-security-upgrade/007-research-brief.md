# Research brief: Outcomes-focused dependency and security upgrade

This brief recommends a way to continue the upgrade without fixing package
versions or implementation steps prematurely. It is intended for the engineer
and the coordinator preparing the next Plan.

## Answer and scope

The engineer wants to roll the software forward, remove vulnerabilities and
adopt as many newer packages as practical. They have no fixed version
requirements. They confirmed this understanding and identified the existing
implementation reports as the source of the blocking examples.

The recommended approach is to define the desired results and evidence in the
Plan, then let implementation select compatible versions using fresh package
and security information. Evaluate dependencies that constrain each other as a
group, and make independently verifiable progress elsewhere when possible.
Keep a whole-solution security and regression check for the final assembled
result; intermediate progress is not final acceptance.

The evidence supports this way of working, but it does **not** establish a
complete, vulnerability-free package graph or prove the application runs with
one. Exact targets, live advisory status and runtime compatibility must be
established when the upgrade is performed.

**Provenance:** The engineer deliberately invoked RPIR Research with the
documents in this folder as the starting point. The objective above incorporates
their subsequent clarification and acknowledged readback. This is a new
Research record in the existing lifecycle; the earlier Research record and
interim implementation reports are evidence, not predecessors authorizing
delivery.

## Evidence and reasoning

- [Plan v3](005-package-compatibility-plan.md), lines 7-29 and 141-143, already
  allows version selection from compatibility evidence, but retains a specific
  SqlClient line and requires a full suite for every dependency batch. Its
  candidate matrix and exclusions further narrow the permitted choices.
- [Implementation report v1](003-implementation-report.md), lines 8-23,
  records successful SDK and central package management work, followed by an
  Aspire candidate that restored but did not pass the audit gate. It reported
  the fixed Aspire line as requiring a newer SqlClient line.
- [Implementation report for Plan v3](006-implementation-report.md), lines
  10-25, reports that the retained Aspire candidate had critical and high
  advisories and that no independent package batch could satisfy the Plan's
  shared clean-audit and full-suite gates while the Aspire graph remained
  unresolved. A Release build subsequently passed, but the full suite was not
  rerun after the latest AppHost SDK correction. These are historical findings,
  not a current audit or a passing baseline.
- [Central package declarations](../../../Directory.Packages.props), lines 3-4
  and 9-25, show central management, transitive pinning and the investigated
  candidate. The published [Aspire SQL hosting package metadata](https://api.nuget.org/v3-flatcontainer/aspire.hosting.sqlserver/13.6.5/aspire.hosting.sqlserver.nuspec)
  demonstrates the coupling: its .NET 10 dependency group requires a newer
  SqlClient and other dependency minima than some central entries. This is an
  example, not a recommended or verified final version.
- [Microsoft's central package management guidance](https://learn.microsoft.com/nuget/consume-packages/central-package-management#transitive-pinning)
  explains that a centrally pinned transitive dependency cannot be downgraded
  below a dependency's requirement. Raising an interdependent set together is
  therefore a supported mechanism for evaluating the conflict; the metadata
  alone cannot prove the whole graph restores, is secure or runs correctly.
- The [local development guide](../../wiki/local-development.md), lines 5-12,
  identifies Docker and Keycloak as local prerequisites. The existing
  [CI workflow](../../../.github/workflows/ci.yml), lines 35-61, 70-106,
  124-151 and 169-205, provides examples of test, SQL, Aspire and browser
  validation that should inform proportionate checks.

## Recommended way forward

Describe the intended outcomes rather than a fixed candidate matrix or a
mandatory package-by-package sequence:

- **Current and supportable software:** Assess the application's dependencies,
  SDK and related tooling using information available at delivery time. Prefer
  suitable supported stable releases; evaluate compatibility and record why a
  package cannot reasonably advance. Stable releases are a recommendation, not
  an engineer-selected prohibition on prereleases.
- **Vulnerability reduction:** Identify direct and transitive package findings
  and relevant code-scanning findings, remediate them, and verify using
  available advisory and scanner data. A successful restore is not a clean
  audit. Do not treat suppressed, unresolved, unavailable or unscanned findings
  as fixed.
- **Working application:** Preserve the intended SQL, migration,
  authentication, API and UI behavior, including the repository's existing
  local Keycloak and Azure Entra boundaries. Validate the assembled application
  with appropriate build, automated tests and runtime checks.
- **Transparent coverage:** Record the package inventory assessed and, for
  each package or coherent group, what advanced or stayed unchanged and why.
  Record discovered advisories, validation results, limitations and any
  unresolved decisions. This makes “as many as practical” assessable without
  requiring every package to reach an arbitrary version.

The Plan can define observable outcomes and meaningful constraints without
locking in a package release, a speculative sequence or a full-solution gate
after every small change. During delivery, evaluate related dependencies
together and use focused checks appropriate to each change. Distinguish an
independently verified improvement from a clean whole-solution baseline. A
remaining unrelated advisory must stay visible; it need not make a focused
check look as though it failed, but it must not be hidden or described as
resolved. The final result still needs integrated audit, build, test and
relevant runtime evidence. Any unresolved finding or unavailable check needs
an explicit outcome and engineer decision rather than an invented pass.

This approach avoids two unhelpful extremes: preserving every old version
constraint can recreate the recorded conflict, while accepting the newest
packages merely because they restore could introduce vulnerabilities or break
the application. Grouping by actual dependency relationships and assessing
behavior provides a middle route. The next Plan owns delivery scope, acceptance,
sequencing and checkpoint strategy; this brief does not authorize implementation.

## ADR inputs and remaining gaps

- **SqlClient and Aspire support lines:** The engineer now says there are no
  fixed version requirements, so evaluating newer compatible lines is within
  the research direction. This is not a selection of a particular version or
  authorization to change an accepted decision. [ADR 007](../../adr/007-sqlclient-support-line.md),
  lines 9-25, records the previous SqlClient choice; [ADR 008](../../adr/008-aspire-support-line.md),
  lines 9-25, records the previous Aspire candidate and its conditions.
  Retaining the old SQL line preserves prior compatibility assumptions but did
  not yield a clean candidate in the reports. Evaluating a newer line offers a
  route around the documented dependency minimum, at the cost of checking SQL,
  migrations and authentication compatibility. Plan should reconcile these
  historical decisions with the current direction and cover any selected
  change without rewriting their history.
- **Central package management and security pins:** [ADR 006](../../adr/006-central-package-management.md),
  lines 9-24, records central management and conditions for removing the named
  pins. Keeping it supports consistent versions; changing or removing pins
  without proving the resulting graph fixed would undermine that protection.
  Reuse the decision where applicable and reconcile any change in Plan.
- **Platform and test-tool baselines:** Plan v3 excludes certain platform and
  test-platform changes. The current request removes fixed version
  requirements but does not select a new target framework, test platform,
  authentication contract or deployment topology. Assess whether a candidate
  changes these commitments and obtain the relevant decision and ADR coverage
  if it does; do not assume that a package upgrade authorizes such a change.
- **Feasibility and residual evidence:** The published dependency metadata and
  NuGet's pinning rules support evaluating a coupled package set; existing CI
  and runtime practices provide a route to validate it. A current clean graph,
  available releases, advisory coverage, the corrected full-suite result and
  live local sign-in remain unestablished. They test the proposed mechanism
  against the actual candidate and environment. Use fresh package metadata,
  resolved-graph and advisory checks, then build, test and run the selected
  application. If a candidate cannot be made secure and compatible, record
  the affected outcome and alternatives rather than claiming completion.
  Live Azure-provider validation may require credentials and authority not
  available to this investigation; report its actual availability separately.

## Investigation and handoff

**Performed:** Read the supplied Research, Plan and interim reports, relevant
ADRs, package declarations, local development guidance and published NuGet
metadata and guidance. The supporting investigators also inspected the
repository's CI and dependency context.

**Not performed:** No fresh restore, audit, build, test, application startup,
scanner re-analysis or provider sign-in was run. Existing report results are
not represented as new validation. No source, Plan or ADR was changed.

This Research brief is `docs/copilot/003-dependency-and-security-upgrade/007-research-brief.md`.
To proceed, select the RPIR Plan coordinator and deliberately request a new
Plan using this inspected physical brief. Publication of this brief does not
approve a Plan or authorize implementation.
