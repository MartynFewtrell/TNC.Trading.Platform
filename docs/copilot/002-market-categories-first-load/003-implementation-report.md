# Implementation report: Market categories first-load download

**Report state:** `Finalized`

## Delivered outcome and progress

All three work items in [Plan v1](002-implementation-plan.md) met their focused delivery gates. The verified outcome is local implementation and controlled validation, not production deployment or independent acceptance.

| Work item | Delivered behavior and principal files |
| --- | --- |
| 1. Durable request | `RequestInitialMarketCatalogueHandler`, `InitialMarketCatalogueRequestProcessor`, `EfInitialMarketCatalogueRequestStore`, and `MarketCategoryInstrumentCollector` admit and process environment-scoped SQL requests. The additive `20261231122021_AddInitialMarketCatalogueRequests` migration, its designer, and `PlatformDbContextModelSnapshot` persist request history. The first-load and scheduled paths coordinate before provider spend; lease and snapshot guards prevent stale first-load publication. Explicit retry preserves the failed row. |
| 2. Scheduled slot and status | `MarketCategoryInstrumentCycleCoordinator`, `EfMarketCategoryInstrumentCycleStore`, `EfMarketCategoryInstrumentRequestBudget`, and `IgMarketCategoriesGateway` distinguish missing setup from ordinary exhaustion. Missing setup does not consume the slot; retry remains bounded. `GetMarketCategoryInstrumentStatusHandler` reports work due now without masking running, pending, or saved failure state. The suspected historical failed slot was not confirmed. |
| 3. Authorized API and page | `MarketCategoryInstrumentEndpoints` and `GetMarketCategoriesWithInterestHandler` expose the trigger and saved status. Operators and Administrators may initiate first load, only Operators can retry, and Viewers read without triggering. `PlatformApiClient`, `MarketCategoriesPagePresenter`, and `MarketCategories.razor` distinguish setup from waiting, poll saved status, and display the saved catalogue. Existing snapshots, including complete-empty ones, take precedence. |

Updated [architecture](../../wiki/architecture.md), [runtime behavior](../../wiki/runtime-behavior.md), [operator guide](../../wiki/operator-guide.md), [API reference](../../wiki/api-reference.md), and [testing and quality](../../wiki/testing-and-quality.md). All five are existing pages; Wiki navigation did not need an edit. No retention or audit policy changed.

**Plan tracking:** Tasks and Steps 1.1, 1.2, 2.1, 2.2, 3.1 and 3.2, and Work Items 1–3, were marked and read back. Work Item 1's child markers were saved before Work Item 2; its parent marker was reconciled later after distinguishing the passing fixture schema upgrade from the separate unavailable deployment-bundle check. Work Items 2 and 3 were marked after their respective validation gates.

**Architectural decisions:** [ADR 001 v2](../../adr/001-durable-market-category-collection.md) covers durable coordination and guarded publication; [ADR 002 v2](../../adr/002-market-category-collection-admission.md) covers the window and shared allowance; [ADR 003 v1](../../adr/003-market-category-preview-and-status.md) covers role and status boundaries; [ADR 004 v2](../../adr/004-market-category-environment-boundary.md) covers applied-environment isolation. The inspected Accepted records were not rewritten. The engineer's deliberate December 31, 2026 Implement invocation with Plan v1 signed off the exact Proposed [ADR 005 snapshot 1](../../adr/005-market-category-first-load.md) for Work Items 1 and 3. The coordinator separately saved Accepted status, decision date and agreement evidence, and read back the entire unchanged substantive decision before dependent source work. Work Item 2's setup and status corrections did not change the architecture.

## Validation

| State | Evidence and consequence |
| --- | --- |
| Performed | Final validation: 110 API and 211 Web unit tests, 89 focused Application tests, 22 gateway tests with mocked transport, and 22 focused Docker SQL tests passed. The Web project was rebuilt after three assertion analyzer warnings were corrected; all 211 tests passed with zero build warnings. The initial-request SQL suite exercised upgrade from the previous migration, fresh contexts, competing claims, environment isolation and snapshot preservation. Earlier Work Item 1 fixture revalidation passed 98 SQL cases; Work Item 2 revalidation passed 120 tests across three suites. EF 10.0.15 generated the migration and reported no pending model changes. The Runner verified 59 local Wiki links, including navigation and heading fragments. |
| Failed, corrected | The first SQL fixture run failed before assertions because its reset dropped the FK parent before the new request table. `SqlServerDatabaseFixture` now drops the child first; the SQL rerun passed. A later 22-case SQL invocation failed at startup because Testcontainers rejected the supplied Docker URI; the default Windows pipe reached the same local daemon and the rerun passed. |
| Unavailable | The separate migration-bundle deployment test was excluded: `pwsh` was unavailable and the fallback would bypass the active `AllSigned` policy for unsigned scripts. The required fixture-based schema upgrade ran successfully; bundle packaging and deployment were not verified. |
| Not run | No live IG, production or separate non-production historical incident probe ran. Controlled tests demonstrate the corrected behavior, not the cause of the reported historical slot. |

Script Runner ran `dotnet test` in the selected worktree, using the full API and Web unit projects and focused Application `MarketCategor`, Infrastructure `IgMarketCategoriesGatewayTests`, and SQL `InitialMarketCatalogueRequestSqlIntegrationTests` and `MarketCategoryInstrumentSqlIntegrationTests` selectors on the integrated change. Final gate commands were successful. The isolated SQL fixture and cleanup helper were removed; pre-existing containers were left running. Build outputs were refreshed. The workspace-local EF scratch directory was left untouched because exact ownership and safe cleanup were not fully verified.

## Local checkpoints

The deliberate invocation covered local, single-work-item checkpoints under `CP-1`. No staged change or local checkpoint commit was made. At the Work Item 1 boundary the parent was held pending interpretation of the excluded bundle check, so no earlier Task 1.1 or 1.2 checkpoint was taken. That decision was reconciled late, after Work Item 2 changed common Infrastructure and Wiki files. At the Work Item 2 boundary, the setup/status tasks were validated together, but the exact single-item file snapshot was no longer isolated from Work Item 1. Work Item 3 also shared the request store and Wiki files and relied on the uncommitted earlier items for its validation. No separately validated per-item staged snapshot was established for Tasks 3.1–3.2 or Work Item 3. No combined commit was assumed authorized. These missed checkpoints are execution departures, not exceptions added to the Plan or failed technical gates. The changes remain local and uncommitted. The last read-only Git check reported an unchanged index and no staged changes; `git diff --check` passed for tracked changes and did not cover untracked additions.

## Identity, lineage and next action

This is the first implementation report for Market categories first-load download, bound to the [physical Plan v1](002-implementation-plan.md) and its direct [Research v1](001-research-brief.md) lineage in this folder. RPIR Implement received a deliberate `rpir-implement` request on December 31, 2026, with the attached Plan as a locator. Its substantive content matched the physical Plan before work. This report is saved as `003-implementation-report.md` alongside those predecessors and preserves the original Plan criteria.

For independent assessment, select **RPIR Review** and deliberately invoke it with this Finalized report.
