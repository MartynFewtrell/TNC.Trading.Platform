# Implementation plan: Dependency, Aspire and security upgrade

Deliver the upgrades in ten separately verifiable work items. Run the entire ten-project test suite after **every** item, including the version-neutral conversion and the final wiki update. A focused check, a green exit without test results, or a later successful run does not replace an item's gate.

## Outcome and boundaries

**Acceptance.** The solution restores with working NuGet audit and no `NU19xx` warnings from Work Item 3 onward, builds in Release, and passes the [full-suite gate](#full-suite-gate) at all ten boundaries. On the final revision, Aspire starts with SQL Server and Keycloak, a seeded local sign-in reaches a protected page, the Scalar UI and OpenAPI document load only in Development, and the affected Radzen tabs work in both Software themes. The three identified log sites no longer emit the recipient or derived redirect destination. Record CodeQL re-analysis separately from local remediation and do not claim alert closure without scanner evidence. The wiki matches the delivered toolchain and test workflow.

**Scope.** The engineer chose Scope C (security, patch, minor, and named major upgrades), the three CodeQL remediations, Central Package Management, and SqlClient `6.1.8` throughout. Build and CI own the toolchain and centrally managed graph; AppHost, ServiceDefaults, API, Infrastructure and Web own affected runtime integrations; the existing test projects own regression evidence. Keep `net10.0`, xUnit v2/VSTest, local Keycloak-in-Aspire and Azure Entra ID. Exclude .NET 11, Aspire 17.1 or later, Dependabot enablement, SqlClient 8, test-platform migration, notification persistence/operational event changes, and feature or UI redesign. Do not deploy, call live brokers or email providers, or change identity, SQL schema, or environment contracts.

**Approach and effects.** Follow the [selected Research scope](001-research-brief.md#intent-and-discovery) and [repository evidence](001-research-brief.md#evidence-and-reasoning). Isolate SDK alignment, version-parity work, security/Aspire, and higher-risk package groups so regressions have a small search space. Keep EF Core, `dotnet-ef` and SqlClient together to avoid a temporary mismatch. Implementation validation needs the approved package feeds, Docker Linux containers and images, Playwright browser downloads, a test-owned development certificate, and a disposable or engineer-authorized SDK/tool environment. Use fixture services and synthetic data; no production secrets, network targets or shared database changes. Existing hosted CI and CodeQL results may be inspected when available; this Plan does not authorize publishing, pushing, triggering workflows, or dismissing alerts.

### Architectural decisions

Both bindings below are to the named sections of the **Proposed v1** ADRs, authored 2026-12-31. The engineer's selections are recorded in [Research v1](001-research-brief.md#adr-inputs-and-remaining-gaps); they are not yet sign-off of the exact ADR snapshots.

| Choice and exact ADR binding | Selection and conditions | Affected work items |
| --- | --- | --- |
| [ADR 006 v1: AC-1, central versions and transitive pins](../../adr/006-central-package-management.md#ac-1-central-versions-and-transitive-pins) | Centralize versions without changing the graph, then enable transitive pinning and add the two fixed pins. Keep auditing enabled; reassess pin removal after Aspire 17.0.3 only with safe unpinned resolution. | 2 and 3; governs version edits in 4–8 |
| [ADR 007 v1: AC-2, align production and test SqlClient](../../adr/007-sqlclient-support-line.md#ac-2-align-production-and-test-sqlclient) | Select `6.1.8` over either 8.0 option. Match EF Core and tooling, verify production/test graph parity and preserve current SQL and authentication contracts. | 4; preserve the line in 5 and 6 |

These are separate records because the NuGet policy and the SQL support line can change independently. The SDK patch, existing Aspire patch line, existing UI and API documentation libraries, retained test platform and bounded log changes do not introduce new architecture. If delivery requires changing a selected support line, adopting a new test platform, changing auth/runtime contracts, or altering UI behavior, hold the affected changes for an engineer decision and an amended Plan. No material choice is currently pending. The runtime compatibility observations are assigned below.

### Local Git checkpoint strategy

**UPGRADE-LOCAL-1.** A deliberate RPIR Implement request with this inspected Plan is the engineer's approval and commit request for the covered strategy. Target only `MartynFewtrell/TNC.Trading.Platform`, this worktree, and `martynfewtrell-fantastic-telegram`; verify actual repository and branch at execution. Do not switch branches or use the main checkout.

RPIR Script Runner alone may stage literal in-scope paths and append a local commit after each successful item gate and before the next item. Consider earlier coherent validated tasks where useful without replacing the item gate. Eligible content is the validated SDK and CI changes, package declarations, narrowly coupled code/test repairs, and directly related wiki changes. Exclude the Plan and its markers, Research, ADRs and sign-off metadata, delivery records, ignored or otherwise local-only files, generated artifacts, secrets and unrelated edits. No phase-record checkpoint, blanket staging, force-add, unstage, cleanup, configuration change, rewrite, branch action or remote effect.

Verify the exact candidate, ownership, repository state, index, HEAD, expected normalization, authorized identity and signing, and consequential hooks, filters and helpers before acting. Honor the repository commit trailer and required controls; do not invoke source-mutating, unassessed or remote helpers in a checkpoint. Validation must apply to the staged snapshot. On conflicting state, unchecked helper effects, permission denial, drift or revocation, withhold the affected Git effect and revalidate on resume. Report each boundary's actual disposition before unrelated work. An unavailable checkpoint is not a technical failure; a commit is not a test result. Update only existing Plan markers and only as their applicable outcomes and gates pass.

## Planned work

| Completion and ID | Intended result | Acceptance reference |
| --- | --- | --- |
| [x] Work Item 1 | Align the .NET SDK, runtime and CI selection. | [Research: toolchain evidence](001-research-brief.md#evidence-and-reasoning) |
| [x] Work Item 2 | Convert package declarations with resolved-version parity. | [ADR 006](../../adr/006-central-package-management.md) |
| [ ] Work Item 3 | Resolve both NuGet advisories and upgrade Aspire/Keycloak. | [Research: Aspire and security evidence](001-research-brief.md#evidence-and-reasoning), ADR 006 |
| [ ] Work Item 4 | Align the Microsoft 10.0.x, EF Core and SqlClient packages and tooling. | [ADR 007](../../adr/007-sqlclient-support-line.md) |
| [ ] Work Item 5 | Update supported minor dependencies without changing service behavior. | [Research: package upgrade scope](001-research-brief.md#answer-and-scope) |
| [ ] Work Item 6 | Upgrade test tooling without losing discovery, browser compatibility, or coverage. | [Research: test tooling risks](001-research-brief.md#assumptions-and-risks) |
| [ ] Work Item 7 | Upgrade Scalar while preserving its Development-only URLs. | [Research: Scalar evidence](001-research-brief.md#evidence-and-reasoning) |
| [ ] Work Item 8 | Upgrade Radzen and preserve tab behavior in both themes. | [Research: Radzen options](001-research-brief.md#patterns-and-options) |
| [ ] Work Item 9 | Remove sensitive or variable inputs from three log sites without changing behavior. | [Research: CodeQL findings and recommended fixes](001-research-brief.md#evidence-and-reasoning) |
| [ ] Work Item 10 | Align the wiki and verify the assembled upgrade. | [Research: final success criteria](001-research-brief.md#recommendation-and-validation) |

## Detailed work items

### Work Item 1: SDK and CI alignment

- [x] **Task 1.1: Establish the unchanged baseline and align SDK selection.**
  1. [x] **Step 1.1.1:** Before edits, run the full-suite gate on the unchanged source with the existing supported SDK and `dotnet-ef` `10.0.15`; preserve fresh TRXs, the resolved package graph and audit findings.
  2. [x] **Step 1.1.2:** Set SDK `10.0.405` in [global.json](../../../global.json), keep `latestFeature`, and make all five `setup-dotnet` steps in [CI](../../../.github/workflows/ci.yml) consume that file. Keep the two EF tool pins at `10.0.15` until Work Item 4.
  3. [x] **Step 1.1.3:** Verify the installed and selected SDK and the `10.0.16` .NET and ASP.NET Core runtime on a compatible runner. Obtain evidence on the targeted patch rather than inferring it from a later roll-forward. Run the full-suite gate and retain the resolved package graph for the edited revision alongside the pre-edit baseline.

**Exit gate:** Baseline and edited revision both pass the full suite. CI and local SDK selection share `global.json`; the targeted SDK/runtime was observed; all projects still target `net10.0`; there are no new audit findings. The two documented advisories may remain until Work Item 3.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the SDK and CI alignment. **Wiki:** Update local-development prerequisites in Work Item 10.

### Work Item 2: Central versions without graph changes

- [x] **Task 2.1: Move version declarations while preserving what resolves.**
  1. [x] **Step 2.1.1:** Inspect all 16 projects in the solution and the resolved graph saved at the end of Work Item 1. After verifying and recording ADR 006 sign-off, add root `Directory.Packages.props` with `ManagePackageVersionsCentrally` and the existing versions. Leave transitive pinning off for this parity item.
  2. [x] **Step 2.1.2:** Remove inline versions from migrated `PackageReference` items; preserve consumer project and framework references, `PrivateAssets`, `IncludeAssets` and `ReferenceOutputAssembly` where present. Do not add a package to the package-free Application project.
  3. [x] **Step 2.1.3:** Compare direct and transitive versions per project and target framework to the post-Work Item 1 graph, so the comparison isolates the conversion from the SDK change. Verify existing package metadata and build roles; run the full-suite gate.

**Depends on:** Work Item 1 and ADR 006. **Exit gate:** Same resolved packages and versions, same references and asset metadata, no new restore or audit warnings, and the full suite passes. The two documented advisories may remain. Resolve graph differences in this item rather than attributing them to later upgrades.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the central file and version-neutral project-file conversion. **Wiki:** Document where versions are maintained in Work Item 10.

### Work Item 3: Fixed transitive pins and Aspire patch

- [ ] **Task 3.1: Clear the known advisories and align Aspire packages.**
  1. [ ] **Step 3.1.1:** Enable `CentralPackageTransitivePinningEnabled` and pin YamlDotNet `18.1.2` and Microsoft.Bcl.Cryptography `10.0.16`. Update `Aspire.Hosting.AppHost`, `Aspire.Hosting.Dotnet`, `Aspire.Hosting.SqlServer` and `Aspire.Hosting.Testing` to `17.0.2`, and `Aspire.Hosting.Keycloak` to `17.0.2-preview.1.26615.6`. Verify the local Aspire CLI `17.0.2` for the runtime check.
  2. [ ] **Step 3.1.2:** Audit the resolved transitive graph. If central pinning exposes a downgrade or conflict, find the actual coupled dependencies and align only within the approved version lines. Do not suppress a warning, disable audit, or override the central policy per project.
  3. [ ] **Step 3.1.3:** Run the full-suite gate. In particular, verify fresh VSTest TRXs for AppHost.UnitTests, Api.IntegrationTests, Web.FunctionalTests and Web.E2ETests. Start an isolated local AppHost and verify SQL initialization, API and Web readiness, and seeded Keycloak sign-in.

**Depends on:** Work Item 2 and ADR 006. **Exit gate:** Both fixed versions resolve in each affected graph, audit works with no `NU19xx` warnings, the full suite passes with the same test-platform contract, and SQL/Keycloak startup and local sign-in succeed.

**Runtime decision rule:** Aspire's generated test entry point has not been exercised on the upgraded graph. If solution discovery or TRX changes, compare ordinary invocation with the existing explicit project form to localize the problem. Fix compatibility within xUnit v2/VSTest and rerun. Do not pass this gate using a filtered suite or alternate runner. If preserving the contract requires migration, return the affected scope to the engineer; independent log and documentation preparation can continue.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the fixed pins, coordinated Aspire updates and any required compatibility repair. **Wiki:** Record verified Aspire and pin-review guidance in Work Item 10.

### Work Item 4: Microsoft packages, EF tooling and SqlClient

- [ ] **Task 4.1: Align the Microsoft release-train packages and SQL dependencies.**
  1. [ ] **Step 4.1.1:** Verify ADR 007 sign-off. Update ASP.NET Core auth, OpenAPI and Data Protection, EF Core, applicable `Microsoft.Extensions.*` and `System.Security.Cryptography.Pkcs` packages to the supported `10.0.x` release train. Use exact `10.0.16` for the EF Core packages and matching Data Protection integration where published; use the [version selection rule](#version-selection-and-alignment). Resilience and ServiceDiscovery belong to Work Item 5, not a downgrade here.
  2. [ ] **Step 4.1.2:** Set SqlClient `6.1.8` centrally and verify production and test consumers resolve it. Set `dotnet-ef` `10.0.16` in both CI jobs and in the local-development instructions. Keep existing project dependency paths and SQL connection and authentication behavior.
  3. [ ] **Step 4.1.3:** Run the full-suite gate, including migration-bundle deployment and rerun, SQL round trips and the auth suites. Compare the resolved EF and SqlClient versions across all applicable projects.

**Depends on:** Work Item 3 and ADR 007. **Exit gate:** Matched EF/tool versions, SqlClient `6.1.8` everywhere it is consumed, successful migration bundle and SQL fixture checks, clean audit and the full suite. A newer incompatible SqlClient requirement calls for an engineer decision, not a test-only override.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for aligned package and tool versions, directly related docs and required compatibility repairs. **Wiki:** Update EF commands in [Local Development](../../wiki/local-development.md) here; confirm them in Work Item 10.

### Work Item 5: Compatible minor dependencies

- [ ] **Task 5.1: Update observability, service connectivity and fixture dependencies.**
  1. [ ] **Step 5.1.1:** Select a compatible published stable set for the existing OpenTelemetry `1.x` packages, ServiceDiscovery/Resilience `10.x`, Azure.Identity `1.x`, and Testcontainers.MsSql `4.x`. Update only those references centrally and keep SqlClient `6.1.8`. Preserve the existing SQL image, service references, client resilience behavior, and OTel configuration.
  2. [ ] **Step 5.1.2:** Run the full-suite gate, covering fixture startup and service connectivity. In isolated local Aspire, confirm API and Web communicate through existing named references and expected logs, traces and metrics are present with no exporter startup error in the configured local telemetry path. Do not contact a production endpoint.

**Depends on:** Work Item 4. **Exit gate:** Update to evidenced compatible releases within the approved lines, audit and full suite pass, SQL fixtures and service resolution still work, and local configured telemetry remains observable. If no compatible release preserves these contracts, separate unaffected packages and escalate the conflict before changing the contract.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the minor dependency set and any necessary compatibility repairs. **Wiki:** No planned workflow change; document only an observed prerequisite or diagnostic change in Work Item 10.

### Work Item 6: Test SDK, runner, collector and browser stack

- [ ] **Task 6.1: Preserve test and coverage evidence after tool updates.**
  1. [ ] **Step 6.1.1:** Capture comparable before-change Cobertura results for collector-enabled projects using the [existing Coverlet workflow](../../../.github/skills/run-coverlet/SKILL.md). Update Microsoft.NET.Test.Sdk to stable `18.x`, xunit.runner.visualstudio to `4.0.2` and coverlet.collector to `10.1.1`. Retain xUnit v2 `2.9.3`, VSTest and TRX.
  2. [ ] **Step 6.1.2:** Upgrade bUnit within the approved minor line with its compatible AngleSharp. Remove AngleSharp's direct reference and central entry only if an inspected usage check and the suite show that bUnit's transitive version is sufficient. Keep Playwright and Playwright.Xunit on matching `1.66.x` versions. Reinstall Chromium from both newly built Playwright project scripts and inspect affected callbacks for synchronous blocking if hangs or failures appear.
  3. [ ] **Step 6.1.3:** Run the full-suite gate; compare named cases, fixture runs and TRXs with the baseline. Collect after-change Cobertura using the same options and compare module presence and line/branch totals. Explain a tooling-related denominator change; do not reduce coverage requirements to pass.

**Depends on:** Work Item 5. **Exit gate:** Clean audit, full suite passes without discovery loss, test names and results remain reconcilable, bUnit loads without compatibility errors, Chromium-backed suites complete without new hangs, and coverage collection still records the expected modules. If an adapter requires a test-platform migration, hold the affected upgrade and return it for decision.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the validated test dependencies and narrowly necessary test compatibility fixes. **Wiki:** Describe the matching browser install, TRX and coverage guidance in Work Item 10.

### Work Item 7: Scalar 3

- [ ] **Task 7.1: Preserve the Development-only interactive API docs.**
  1. [ ] **Step 7.1.1:** Update Scalar.AspNetCore to a stable `3.x` version; keep the API mapping, OpenAPI document and dashboard link unchanged unless a compatible API call must be substituted.
  2. [ ] **Step 7.1.2:** Run the full-suite gate. On an isolated Development host, follow the dashboard's `/scalar/v1` link, verify the UI renders and fetches `/openapi/v1.json`, and verify the two routes are not mapped outside Development using the existing host/test configuration.

**Depends on:** Work Item 6. **Exit gate:** Clean audit, full suite passes, both URLs work in Development and are absent outside it, and the dashboard link still reaches Scalar. Fix an in-scope integration mismatch; do not approve a new URL or exposure.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the Scalar package and any required mapping/test repairs. **Wiki:** No route change; update version guidance in Work Item 10 only if the wiki names a version.

### Work Item 8: Radzen 13

- [ ] **Task 8.1: Preserve tab rendering and selection in both themes.**
  1. [ ] **Step 8.1.1:** Update Radzen.Blazor to stable `13.x`. Inspect the current tab rendering; if needed, repair only affected styling in Account Preferences, Account Details and Market Category Instruments using supported CSS variables or component parameters. Update brittle bUnit selectors to assert selection and content rather than internal generated markup where affected.
  2. [ ] **Step 8.1.2:** Run the full-suite gate. Visually exercise the three affected tab surfaces using `software` and `software-dark`: selected state, content, contrast and narrow layout. Check that the theme switch and reload persistence still work.

**Depends on:** Work Item 7. **Exit gate:** Clean audit, full suite passes, both themes preserve the expected tab behavior and layout, and selection/content tests still cover the behavior. If the current visual contract cannot be preserved with compatible Radzen features, hold the UI change for an engineer decision rather than redesigning it.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the Radzen package and evidence-backed UI compatibility changes. **Wiki:** No user workflow change; verify theme guidance remains accurate in Work Item 10.

### Work Item 9: Defensive log remediation

- [ ] **Task 9.1: Remove sensitive diagnostics without changing dispatch or navigation.**
  1. [ ] **Step 9.1.1:** In `RecordedNotificationProvider` and `AzureCommunicationServicesEmailNotificationProvider`, omit the recipient from log messages or use the existing redaction marker. Follow `SmtpNotificationProvider` or `NotificationDispatcher`; leave message delivery, stored records and operational events unchanged.
  2. [ ] **Step 9.1.2:** In `RedirectToAuthorizationOutcome.razor`, replace the derived destination in the log with a fixed outcome label and the authentication flag. Preserve the existing computed redirect, audit behavior and navigation.
  3. [ ] **Step 9.1.3:** Exercise the affected behavior with benign synthetic inputs and existing offline seams. Verify rendered log text and structured fields do not contain the recipient or redirect destination and that outcomes are unchanged. If an offline ACS success path is unavailable, inspect the success log call and verify the existing provider behavior tests; record that coverage limit instead of calling ACS.
  4. [ ] **Step 9.1.4:** Run the full-suite gate. Record exact alert IDs and locations and the CodeQL result for a revision containing the changes if an authorized analysis already exists. If none does, record closure as unverified, with repository maintainers to confirm after re-analysis via their existing CodeQL setup.

**Sequence:** Run after Work Item 8 for attribution; the log fixes do not depend on upgraded packages. **Exit gate:** Clean audit, full suite passes, all three log sites are demonstrably remediated and dispatch/navigation behavior is preserved. If fresh analysis on the changed code still flags one of the sites, investigate and correct it in scope or report the unresolved finding; never dismiss it as a substitute for remediation. Hosted closure is separate evidence, not inferred from local results.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the three source fixes and their directly related tests. **Wiki:** No change to notification persistence or operator workflows; update only affected log examples if any exist.

### Work Item 10: Wiki and final assembled validation

- [ ] **Task 10.1: Document the delivered workflow and verify the final revision.**
  1. [ ] **Step 10.1.1:** Update [Local Development](../../wiki/local-development.md) and [Testing and Quality](../../wiki/testing-and-quality.md) for verified SDK/runtime, Aspire/EF/tool prerequisites, central versions, browser installs, test execution and diagnostic guidance. Correct the integration prerequisite to fixture-owned SQL where still described as pre-existing. Record the Aspire 17.0.3 pin-reassessment condition without promising pin removal. Check affected links and keep historical evidence unchanged.
  2. [ ] **Step 10.1.2:** Run the full-suite gate after the docs edits. On the final revision verify runtime readiness, seeded Keycloak sign-in, both Development-only Scalar routes, and both Radzen themes. Reconfirm fixed dependency and SqlClient resolutions, source-level log remediation, and actual CodeQL verification status.

**Depends on:** The preceding nine gates. **Exit gate:** The final wiki reflects the observed workflow and links resolve; clean restore/audit, Release build and the full suite pass; the final integrated runtime and UI checks pass; CodeQL closure is reported accurately.

**Checkpoint:** `UPGRADE-LOCAL-1` after the gate, for the aligned wiki. **Wiki:** Both named pages change; no changes to retention, audit, or other operator policies.

## Execution and validation

### Full-suite gate

Run this gate once before edits to establish the baseline, and on the completed candidate for **each** work item before its checkpoint and the next item. Use a fresh results directory tagged with the item and attempt. The [solution inventory](../../../TNC.Trading.Platform.slnx#L14-L35) and [CI workflow](../../../.github/workflows/ci.yml#L48-L212) define the population:

| Suite | Test projects (all tests, no filters) |
| --- | --- |
| Fast | Application.UnitTests, Infrastructure.UnitTests, Api.UnitTests, Web.UnitTests, AppHost.UnitTests, Architecture.IntegrationTests |
| Docker-backed | Infrastructure.IntegrationTests, Api.IntegrationTests, Web.FunctionalTests |
| Browser | Web.E2ETests |

1. Verify the selected SDK/runtime, Docker Linux containers, the matching `dotnet-ef`, the trusted HTTPS development certificate, and PowerShell. Use isolated fixture SQL/Keycloak and local IG stubs; let fixtures own randomized endpoints, bounded readiness and cleanup. Avoid competing AppHosts or another concurrent suite. In a shared environment, obtain an authorized test-owned environment rather than changing another user's tools or trust state.
2. From the repository root, run the following in order. Check each exit code. At baseline and whenever the Playwright version changes or browsers are missing, install Chromium from both built `playwright.ps1` scripts under the FunctionalTests and E2ETests `bin\Release\net10.0` directories (`pwsh -File <script> install chromium`; CI includes `--with-deps`). Install project dependencies only after a manifest change or a missing-dependency failure. The first audit records the known advisories; Work Items 1 and 2 allow only those same advisory/project combinations. From Work Item 3 onward, require successful audit with no `NU19xx` warnings, including audit-feed failures. Use `dotnet list TNC.Trading.Platform.slnx package --include-transitive` to identify resolved versions for graph checks.

   ```powershell
   $gate = 'wi-01' # Use 'baseline' or the current work item ID.
   $results = Join-Path (Get-Location).Path "artifacts\test-results\$gate-$(Get-Date -Format 'yyyyMMdd-HHmmssfff')"
   dotnet restore TNC.Trading.Platform.slnx --force-evaluate -p:NuGetAudit=true -p:NuGetAuditMode=all
   dotnet list TNC.Trading.Platform.slnx package --vulnerable --include-transitive
   dotnet build TNC.Trading.Platform.slnx --no-restore --configuration Release
   # Install matching Chromium here when required.
   dotnet test TNC.Trading.Platform.slnx -m:1 --configuration Release --no-build --no-restore --results-directory $results --logger trx
   ```

3. Verify fresh TRX evidence by assembly: all ten projects executed tests, zero failures, no aborted runs, no new skips and no lost cases. Document any existing baseline skips, and reconcile identities and counts to the baseline plus intentional additions; a renamed test still needs equivalent coverage. A tool exit code or aggregate count is not enough. When troubleshooting missing discovery, use CI's unfiltered per-project `dotnet test` form with a distinct directory and named TRX for every project; restore ordinary solution discovery before passing the gate. If using existing authorized CI evidence for the candidate, require the exact candidate revision to have passed all stages through `solution-summary`, with all projects represented. Cancelled or skipped stages and missing TRXs do not count.
4. Record the candidate, SDK/runtime, audit output, project-by-project executions and relevant focused/manual evidence. A failed, incomplete or unavailable suite leaves the item unchecked. If baseline fails, diagnose or resolve the environment before proceeding; do not normalize an existing failure into a pass. If a candidate fails, diagnose the first affected item and rerun its entire suite after correction. Do not start the next change batch until this gate passes. Retain the last validated state and the failure evidence without weakening tests, removing security pins, or discarding unrelated edits.

For manual runtime checks, use the repository's [local run entry](../../wiki/local-development.md#run) and [Aspire's official guidance](https://aspire.dev/). Reuse isolated test data and named Aspire resources/endpoints, not a production or live broker connection. Stop the validation host before the next full run; leave unrelated or persistent infrastructure untouched. Capture sanitized diagnostics only.

### Version selection and alignment

Verify version availability and target/runtime compatibility against the configured package source. Use the exact versions named above. Where Research selected only a line, choose the latest compatible published stable, non-floating release within it, record the exact version and source, and keep tightly coupled packages compatible. The Keycloak preview is the only newly selected prerelease. Verify references and stale pins across root `global.json`/`Directory.Packages.props`, the `src/` and `test/` projects named by the solution, CI and active tools/scripts, and the two wiki pages. Exclude generated outputs, historical ADRs and RPIR records, and archived work packages. The scan is complete when active version owners agree, unchanged lines are intentional, and the resolved graph confirms the intended versions. If a selected target is unavailable or incompatible without a material scope change, preserve the evidence and seek an engineer decision rather than broadening the upgrade.

### Handoff

- **Plan readiness assurance:** RPIR Stage Assurance independently assessed the saved v1 on 2026-12-31. The coordinator added the post-Work Item 1 package-graph baseline, linked both ADR bindings, and clarified fresh full-suite evidence. Stage Assurance rechecked that revised substantive v1 and found no unresolved deliverability issue. This is advisory, not approval. The baseline, gates and runtime checks remain implementation work.
- **Next manual action:** Select RPIR Implement and deliberately invoke it with this physical Plan v1. Under the applicable exact-ADR policy, that invocation signs the [two bound Proposed snapshots](#architectural-decisions). Implement verifies both preimages and records each sign-off with readback before dependent edits; the invocation alone does not record `Accepted`. The Plan authorizes only the described scope and local checkpoints, not acceptance, push or deployment.

## Identity and lineage

- **Receiving entry:** RPIR Plan, deliberate `rpir-plan` request to plan the researched updates with a full test run after every work item. This request authorizes planning, not implementation.
- **Subject and version:** Dependency, Aspire and security upgrade, implementation Plan v1, 2026-12-31. Physical record: `docs/copilot/003-dependency-and-security-upgrade/002-implementation-plan.md`.
- **Direct predecessor:** [Research brief, v1, 2026-12-31](001-research-brief.md), read in this lifecycle folder and matched to the user-supplied attachment. The inspected physical brief's SHA-256 is `d1d1b29451ea45236d814a82274c953d03bfa01bdb484531ed8334544d3a1c39`.
- **Provenance:** The Plan request supplied the Research brief as an attachment; the attachment identified the canonical physical predecessor. The original Research objective and scope decisions remain in that brief.
- **Physical output:** The numbered Plan and two separate Proposed ADRs were saved and read back. No source, configuration or Git changes were made during planning.
