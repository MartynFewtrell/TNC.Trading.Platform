# Implementation report: Market categories first-load remediation

**Report state:** `Interim`

## Delivered outcome and progress

The correction pass addressed the seven findings in [Review 004](004-review-report.md#findings) under the original [Plan v1](002-implementation-plan.md). Controlled checks passed for the corrected behavior. Work Item 1 remains open because the Plan also requires an unfiltered Infrastructure integration result.

| Work item | Delivered correction |
| --- | --- |
| 1. Durable request | `MarketCategoryInstrumentScheduleGuard` allows a fenced first-load attempt to cross an internal slot without relaxing the environment, revision, trading window, deadline, lease or budget guards. `EfInitialMarketCatalogueRequestStore` checks persisted allowance and usable credentials for the applied environment inside its admission transaction. Retry binds to the displayed failed request ID; a delayed duplicate cannot retry a failed successor. `InitialMarketCatalogueRequestProcessor` saves an allowance that cannot fit one attempt as `WaitingForSetup` with `AllowanceTooSmall`, distinct from ordinary exhaustion, without offering retry. No schema change was needed. |
| 2. Scheduled status | `EfMarketCategoryInstrumentStatusReader` continues to count budget-only debits but does not interpret their unfenced default `Pending` rows as scheduled attempts. A due slot remains due until real scheduled progress takes precedence. |
| 3. API, page and Wiki | The API and Web client carry the failed request ID. The `MarketCategories` page distinguishes an undersized allowance from a spent allowance, labels work due now, and shows the saved table before one cancellable schedule and quota refresh. Polling stops on completion. The [API reference](../../wiki/api-reference.md#first-catalogue-download) distinguishes `Accepted` from actually queued work and documents stale retry and the safe `503`. The [operator guide](../../wiki/operator-guide.md), [runtime behavior](../../wiki/runtime-behavior.md#initial-catalogue-collection), and [testing guidance](../../wiki/testing-and-quality.md) reflect the changes. |

**Plan tracking:** Reopened the affected existing markers when Review 004 disproved completion. Steps 1.1.1 and 1.2.2–1.2.3 and Tasks 1.1–1.2 were restored after their focused Application and SQL checks passed. Task 2.2 and its Steps, and the affected Tasks and Steps in Work Item 3, were restored after the successful rechecks. Work Items 2 and 3 are checked. Their markers were reconciled together after the integrated recheck, not before Work Item 3 editing began. Readback confirmed Work Item 1 is the only remaining open marker; the Plan substance and prior records were not rewritten.

**Decision evidence:** [ADR 005 snapshot 1](../../adr/005-market-category-first-load.md#first-load-trigger-and-execution) remains Accepted for Work Items 1 and 3. The physical postimage matches the Accepted blob at `27850a96e81aa629ac0e5b34cca7b88652ea7feb` after checkout line-ending normalization. Compared with Proposed blob `063acb2549d1e9a83e78b84729e4f0b6c86b4ebd`, only status, date and agreement evidence changed. The original December 31, 2026 Implement invocation and separate recording and readback are documented in [the prior report](003-implementation-report.md#delivered-outcome-and-progress). This pass did not re-sign or rewrite it. The unchanged Accepted [ADR 001 v2](../../adr/001-durable-market-category-collection.md#decision-and-conditions), [ADR 002 v2](../../adr/002-market-category-collection-admission.md#decision-and-conditions), [ADR 003 v1](../../adr/003-market-category-preview-and-status.md#decision-and-conditions), and [ADR 004 v2](../../adr/004-market-category-environment-boundary.md#decision-and-conditions) retain their original agreement evidence and Plan bindings. The corrections preserve durability, fenced publication, role authority and environment isolation; Work Item 2 changes status interpretation, not the architecture.

## Validation

RPIR Script Runner ran `dotnet test --no-restore` against the named test projects from the selected worktree, using .NET SDK `10.0.401` and existing restore assets.

| State | Evidence and consequence |
| --- | --- |
| Performed | Application UnitTests with `FullyQualifiedName~MarketCategor`: 89 passed. Infrastructure UnitTests with `FullyQualifiedName~IgMarketCategoriesGatewayTests`: 22 passed. Infrastructure IntegrationTests with `FullyQualifiedName!~MigrationBundleDeploymentTests`: 103 passed on recheck. SQL coverage included upgrade from the prior schema, admission after credentials or allowance are removed, delayed duplicate retry, slot crossing with mocked transport, closure and lease fencing, distinct allowance outcomes with no transport calls, and budget-only debits versus actual scheduled progress. |
| Performed | API UnitTests: 113 passed. Web UnitTests: 219 passed. API IntegrationTests selector `FullyQualifiedName~RequestInitialCatalogue_ShouldEnforceRoleBindingAndSetup_WhenEnvironmentHasNoSnapshot`: one passed through hosted synthetic authentication and HTTP, covering Viewer denial, Operator setup-required, malformed retry, and no persisted request. The hosted build reported `NU1903` warnings for `Microsoft.Bcl.Cryptography` and `YamlDotNet`; dependency changes were outside this remediation. Offline Wiki validation checked 59 local links, including six fragments. |
| Failed, corrected | The first SQL due-status regression stopped before its status assertions because the fake applied environment did not enable market-data access. The fixture now opts in for that test only; the full filtered SQL suite passed on rerun. The initial link-check launcher was unavailable; the equivalent PowerShell link check passed. |
| Unavailable | No unfiltered Infrastructure IntegrationTests result. `pwsh` was unavailable and the test's fallback would bypass the active `AllSigned` policy for unsigned migration scripts. The fallback was not used. The fixture schema upgrade does not verify deployment-bundle creation or execution. |
| Not run | The four startup ownership theory cases share a SQL fixture with the bundle case. A separate selector was considered, but preflight could not verify the exact cleanup image tag without risking a pull. No live provider, production probe, historical incident attribution or interactive browser token validation ran. |

Builds refreshed local build output. The hosted fixture removed the disposable SQL and Keycloak containers. Its persistent Mailpit container and network were left in place because exclusive use could not be established; the fixture intentionally retains its startup lockfile. Pre-existing Docker resources were preserved. No live IG, deployment, or signing-policy change occurred.

## Local checkpoints

The deliberate remediation invocation covered the original `CP-1` strategy, not a combined commit. Neither the earlier delivery nor this pass established a separately validated, single-item staged snapshot. No files were staged or committed.

| Boundary | Disposition in this pass |
| --- | --- |
| Work Item 1, Tasks 1.1–1.2 | The focused checks passed, but the parent gate remains open. The candidate includes untracked files containing the prior delivery and retry changes coupled to Work Item 3. No independently validated Task-only snapshot was available. Consider a Work Item 1 candidate after the missing check only if its content can be isolated and validated under `CP-1`. |
| Work Item 2, Task 2.2 | The SQL fixture failure prevented a validated checkpoint before Work Item 3 editing. After repair, the passing test exercised the integrated worktree. The shared runtime Wiki page and SQL validation inputs include other work; no separate, validated candidate was established. This was a late reconciliation, not a timely checkpoint. |
| Work Item 3, Tasks 3.1–3.2 | API and Web checks validate the coupled retry path and persisted outcomes from Work Item 1. A staged snapshot of only Work Item 3 was not established or validated; a combined checkpoint is not covered by `CP-1`. The changes remain local and uncommitted. |

Final read-only Git checks found branch `martynfewtrell-fuzzy-potato` still at `96c7ab8bf3b1594660e85139024a3deec6877b63`, an empty staged diff and an unchanged index. Tracked whitespace validation passed, and a separate scan covered the existing untracked C# and Markdown files. This is not acceptance evidence.

## Identity, lineage and next action

This is the second implementation pass and the first remediation pass, saved as `005-implementation-report.md` in the original lifecycle folder. RPIR Implement received the deliberate `rpir-remediate-review` invocation with the attached Review, independently matched it to the physical [Review 004](004-review-report.md), and inspected its [Finalized report](003-implementation-report.md), the original [Plan v1](002-implementation-plan.md), and [Research v1](001-research-brief.md). The earlier report and Accepted ADRs were preserved.

Resume RPIR Implement with Plan v1 and Review 004 after a policy-compliant PowerShell environment is available for the full Docker-backed Infrastructure suite. Recheck Work Item 1 against that result and update this Interim report in place. Independent Review is not yet due.
