# Implementation plan: Market categories first-load download

## Outcome and boundaries

- **Outcome and acceptance:** On an applied environment with no saved category snapshot, an Operator or Administrator can initiate one durable first-load download when required configuration is present. The page shows saved request progress, waits safely for the next trading window or available allowance, and displays the saved catalogue when collection completes. Configuration-caused scheduled prerequisite failures do not consume the day's slot, and status distinguishes work that is due now from the next future slot boundary.
- **Change boundary:**
  - **Affected areas and owners:** Application request and schedule coordination; Infrastructure SQL persistence; Platform API request and read contracts and collector; Web API client, Market Categories presenter and page; focused Application, Infrastructure, API and Web tests. Implement owns source and test changes.
  - **Inclusions and exclusions:** Include the initial request path, environment-scoped idempotency, durable status, guarded background processing, first-load UI, bounded polling, safe failure and Operator retry, setup-related scheduled-slot handling, and due-now status. Exclude stale-but-existing catalogues, changes to normal refresh behavior when a snapshot exists, Viewer-triggered work, provider calls outside the trading window, platform-wide Live enablement, new external services, and unrelated work-package artifacts.
  - **Compatibility and security:** Preserve the existing applied-environment boundary, Viewer read access, Operator and Administrator write authority, shared daily allowance, schedule guards, safe error responses, and per-category request admission. Do not expose credentials, provider bodies, or internal lease details.
  - **External effects and dependencies:** Collection makes IG calls and spends the shared request allowance only through existing guarded paths. SQL schema changes require the repository's normal migration and test-fixture handling. No live-provider validation is required or authorized by this Plan.
- **Approach:** Add a distinct or safely generalized SQL-backed initial-catalogue request, admitted idempotently per applied environment and processed by the API collector using `RefreshMarketCategoriesHandler` and the existing schedule and allowance controls. Return saved state through Market Categories reads; trigger only from the first-load page path under the existing Operator policy. Reuse bounded polling patterns from the instrument page. Separately correct configuration-caused scheduled prerequisite handling and due-now status. The inspected source patterns include `RefreshMarketCategoriesHandler`, `MarketCategoryInstrumentCollector`, `MarketCategoryInstrumentRequestProcessor`, the EF request store and entity, `MarketCategoryInstrumentCycleCoordinator`, `GetMarketCategoryInstrumentStatusHandler`, `MarketCategoryInstrumentEndpoints`, `GetMarketCategoriesWithInterestHandler`, `MarketCategoriesPagePresenter`, and `MarketCategories.razor`. This follows Research v1's supported components and the existing SQL request, guarded publication, environment, role, and response patterns. A synchronous page call was not selected because it ties provider work to the browser request and has no durable pending state.
- **Architectural choice coverage and ADR binding:**
  - **Durable first-load trigger and execution:** Engineer selected the SQL-durable request in Research v1, “ADR inputs and remaining gaps,” choice 1. Bind to [ADR 005](../../adr/005-market-category-first-load.md), Proposed v1, “First-load trigger and execution.” Its exact selection evidence is the inspected Research v1; actual ADR sign-off is not claimed. Affected Work Items: 1 and 3.
  - **Trading window and allowance:** Engineer selected waiting for the next window in Research v1, choice 2. Bind to [ADR 002](../../adr/002-market-category-collection-admission.md), Accepted v2, “Decision and conditions” → “Trading window” and “Allowance and provider failures.” Its Record metadata records the Research decisions and the 2026-12-29 deliberate Implement invocation that signed off the exact Proposed v2. The new request must wait without provider calls until eligible and preserve cause-specific allowance handling. Affected Work Items: 1 and 3.
  - **Trigger and retry authority:** Engineer selected Operators and Administrators only in Research v1, choice 3. Bind to [ADR 003](../../adr/003-market-category-preview-and-status.md), Accepted v1, “Decision and conditions” → “Preview and retry authority.” Its Record metadata records the Research decisions and the 2026-12-29 deliberate Implement invocation that signed off the exact Proposed v1. Viewers may observe saved state but cannot trigger or retry; retry remains Operator-only under ADR 003. Affected Work Item: 3.
  - **Environment and collection boundaries:** Bind environment-scoped work to [ADR 004](../../adr/004-market-category-environment-boundary.md), Accepted v2, “Decision and conditions” → “Environment-neutral collection,” and durable request/collector coordination to [ADR 001](../../adr/001-durable-market-category-collection.md), Accepted v2, “Decision and conditions” → “SQL request queue” and “Publication and run provenance.” Each Record metadata section records its Research decision evidence and the 2026-12-29 deliberate Implement invocation that signed off the exact Proposed version. This Plan introduces no change to those decisions. Affected Work Items: 1 and 3.
  - **Routine repairs:** Configuration-caused slot handling and due-now status are architecture-preserving repairs per Research v1, “ADR inputs and remaining gaps”; no additional ADR is required.
- **Architecture boundaries and unresolved conditions:** Keep initial-catalogue request state distinct from per-category admission unless an extension demonstrably preserves existing uniqueness and retry rules. A failed prerequisite must distinguish missing credentials or unset/zero configured allowance from ordinary exhausted allowance; do not treat all `AllowanceExceeded` results as setup failures. The research assumption that a pre-setup slot failed is unverified and is not required for the code-supported correction.
- **Local Git checkpoint strategy:**
  - **Strategy reference:** `CP-1`.
  - **Authorization:** Only a deliberate Implement request with this inspected Plan authorizes unchanged covered checkpoints. This Plan itself authorizes no current Git effects.
  - **Repository/worktree and branch selection:** This repository's current worktree and branch `martynfewtrell-fuzzy-potato`; verify actual repository and branch at each checkpoint. Do not switch branches.
  - **Covered content and effects:** After each validated Work Item, consider one coherent local staging and append-only commit containing only that Work Item's approved source, test, migration and required documentation changes.
  - **Exclusions:** No unrelated or pre-existing changes, ignored files, secrets, generated artifacts, force-add, amend, reset, cleanup, branch changes, push, or remote effects.
  - **Executor and candidate validation:** RPIR Script Runner owns each checkpoint. Inspect the literal candidate, repository state, staged diff, validation evidence, and actual local hooks, filters, signing and permissions before staging or committing. Keep the candidate limited to the exact Work Item.
  - **Local policy and helpers:** Follow the consumer repository's existing Git identity/signing and hook policy as observed at execution; do not bypass or alter it.
  - **Validity and revocation:** Revalidate at each boundary. Hold a checkpoint if the worktree, candidate, policy, helper effects, permission, or approval has materially changed or cannot be verified; report a specific supported deferral and its later boundary if one remains.

## Planned work

| Completion and ID | Intended result and affected area | Source / acceptance criterion |
| --- | --- | --- |
| [ ] Work Item 1 | Add durable, environment-scoped initial catalogue request and guarded collector processing in Application, Infrastructure, API-hosted worker and SQL. | Research v1, “Patterns and options” A; ADR 001 v2 and ADR 005 v1. Likely sources: `src/TNC.Trading.Platform.Application/Features/MarketCategories/RefreshMarketCategoriesHandler.cs`, `src/TNC.Trading.Platform.Api/Hosting/MarketCategoryInstrumentCollector.cs`, `src/TNC.Trading.Platform.Application/Features/MarketCategoryInstruments/MarketCategoryInstrumentRequestProcessor.cs`, and the corresponding Infrastructure EF request store/entity and `PlatformDbContext`. The request is idempotent and persisted, survives request/page/process boundaries, and completes only through the existing guarded schedule, allowance and snapshot path. |
| [x] Work Item 2 | Correct configuration-caused scheduled prerequisite failure and due-now status behavior in Application schedule/cycle/status logic. | Research v1, “Answer and scope” and “Recommendation and validation”; ADR 002 v2. Likely sources: `MarketCategoryInstrumentCycleCoordinator.cs`, `EfMarketCategoryInstrumentCycleStore.cs`, `IgMarketCategoriesGateway.cs`, `GetMarketCategoryInstrumentStatusHandler.cs`, and `MarketCategoryInstrumentSchedulePolicy.cs` in their existing Application/Infrastructure feature folders. Setup failures do not consume the slot, ordinary exhausted allowance keeps its existing disposition, and status does not report a future boundary when eligible work is due now. |
| [x] Work Item 3 | Expose authorized request/status API behavior and deliver first-load, waiting, polling, result and retry UI behavior. | Research v1, “Answer and scope,” choices 1–3, and “Recommendation and validation”; ADRs 002–005. Likely sources: `MarketCategoryInstrumentEndpoints.cs`, `GetMarketCategoriesWithInterestHandler.cs`, `MarketCategoriesEndpointMapping.cs`, the Market Categories API contract/client, `MarketCategoriesPagePresenter.cs` and `MarketCategories.razor`. Authorized users trigger only for an environment without a saved snapshot; Viewers cannot trigger; Operator-only retry and saved status are visible with bounded polling. |

## Detailed work items

### Work Item 1: Durable environment-scoped catalogue request

- [x] **Task 1.1: Persist and admit the initial request**
  1. [x] **Step 1.1.1:** Define the request state and idempotent admission boundary for the applied `BrokerEnvironmentId`, preserving per-category request uniqueness and admission behavior.
  2. [x] **Step 1.1.2:** Add the SQL model, store, migration and focused persistence coverage; verify request state survives fresh contexts and restart.
- [x] **Task 1.2: Process requests through guarded collection**
  1. [x] **Step 1.2.1:** Integrate a distinct or safely generalized request processor with the API collector and existing catalogue refresh handler.
  2. [x] **Step 1.2.2:** Recheck environment, snapshot eligibility, window, allowance and publication coordination at processing time; persist safe queued, waiting, running, completed and failed outcomes.
  3. [x] **Step 1.2.3:** Test repeated admission, competing claims, environment changes, waiting outside the window, allowance denial, completion and preservation of the last saved snapshot.

**Acceptance:** A request is durably saved and scoped to the applied environment; repeat admission does not create duplicate active initial work; the worker uses the existing guarded catalogue path and shared allowance; saved state accurately explains pending or terminal work; a page or API process ending does not erase the request.

**Exit gate:** Acceptance is met, focused Application and Infrastructure SQL tests pass, and the migration/model and request behavior are covered without live IG calls. Record evidence for persistence, concurrency/idempotency and guarded processing.

**Validation:** Run the focused Application unit tests and the Infrastructure IntegrationTests project with its documented Docker-backed SQL fixture. Tests must prove persisted environment scoping, idempotent admission and safe competing claims. No production database or live provider is used.

**Commit plan:**
- **Strategy reference:** `CP-1`.
- **Normal post-validation boundary:** After this Work Item's acceptance and required tests pass.
- **Coherent content and purpose:** Request model/store/migration, collector processing integration, and their Application/Infrastructure tests form one durable processing unit.

### Work Item 2: Setup-aware cycle and due-now status

- [x] **Task 2.1: Preserve retryable setup outcomes without burning the slot**
  1. [x] **Step 2.1.1:** Preserve enough cause information to distinguish missing credentials and unset/zero configured allowance from ordinary allowance exhaustion.
  2. [x] **Step 2.1.2:** Ensure configuration-caused prerequisite failures do not mark the current daily slot observed or strand it behind a terminal failure; respect the existing bounded retry/attempt policy and do not reset counters on every tick.
  3. [x] **Step 2.1.3:** Add deterministic tests for missing credentials, unset/zero allowance, ordinary exhausted allowance, setup becoming valid, retry limits and no duplicate scheduled work.
- [x] **Task 2.2: Report due-now status accurately**
  1. [x] **Step 2.2.1:** Use current slot eligibility and observed cycle state to distinguish “due now” from the next future boundary, while retaining running, pending, waiting and failure state.
  2. [x] **Step 2.2.2:** Add fixed-clock status tests for one daily slot, already-observed work, a running cycle, and future/out-of-window boundaries.

**Dependencies:** None on Work Item 1; the changes must preserve its schedule and allowance contract when integrated.

**Acceptance:** A missing credential or unset/zero allowance does not consume the scheduled slot; ordinary exhausted allowance retains its established waiting behavior; setup becoming valid allows a bounded eligible retry rather than being hidden until tomorrow. When a slot is due and unobserved, status reports “due now”; it does not overwrite a running or pending state or mislabel the next actual boundary.

**Exit gate:** Acceptance is met and focused Application tests pass for each failure cause, retry-count edge, and due-status boundary. Existing schedule, allowance, snapshot and no-duplicate behavior remains covered. The runtime assumption is not presented as confirmed.

**Validation:** Run the focused Application unit tests with deterministic clocks and controlled stores. Include regressions for `UnsupportedEnvironment`, unset/zero allowance and ordinary exhausted allowance. If implementation-time runtime evidence is available in an authorized non-production environment, inspect today's applied-environment cycle row and available collector logs; a failed row supports occurrence but may not identify cause. If no failed slot is found, or the cause cannot be attributed, retain that uncertainty and use controlled tests to establish the code behavior; do not add unapproved production probes or provider calls.

**Residual factual unknown:**
- **Supported mechanism and evidence:** Research v1 and the inspected cycle, budget, status and schedule components support correcting cause-specific slot handling and due-now status.
- **Why it remains unknown:** Research v1 says the suspected pre-setup failed slot was not observed at runtime. Existing persisted outcome/log evidence may show a failed prerequisite without preserving the precise configuration cause.
- **Bounded observation and interpretation:** If authorized non-production evidence is available, inspect the applied environment's current-day `InstrumentCollectionCycleStates` row and collector tick logs. A failed cycle confirms a failed slot, not necessarily why it failed. No failed cycle leaves the incident assumption unsupported. Controlled tests distinguish setup failures from ordinary exhausted allowance and do not claim historical diagnosis.
- **Affected Work Items, effects and acceptance:** Work Item 2's code correction and tests are supported regardless of whether the historical slot failure is confirmed; no acceptance criterion depends on a production incident being proven.
- **Permitted responses and escalation:** Implement the source-supported correction and test each cause. If evidence suggests a different failure mechanism or requires new instrumentation/architecture, stop only that material expansion and return to the engineer for Plan resolution; do not silently widen scope.
- **Independent work:** Work Items 1 and 3 can proceed within their approved criteria.

**Commit plan:**
- **Strategy reference:** `CP-1`.
- **Normal post-validation boundary:** After this Work Item's acceptance and required Application tests pass.
- **Coherent content and purpose:** Cycle cause/retry and status policy changes with their focused tests form one schedule correctness unit.

### Work Item 3: Authorized API and first-load page behavior

- [x] **Task 3.1: Add the trigger and saved-state API contract**
  1. [x] **Step 3.1.1:** Add an Operator/Administrator-only idempotent trigger for an environment with no saved catalogue snapshot; do not admit work when credentials or configured allowance are missing.
  2. [x] **Step 3.1.2:** Expose safe saved request state on the existing Market Categories read path so Viewers can observe progress without initiating work.
  3. [x] **Step 3.1.3:** Test authorization, Operator-only retry, no-snapshot admission, missing configuration, existing-snapshot no-op, idempotency, saved status and safe failure mapping.
- [x] **Task 3.2: Show first-load progress and result in Web**
  1. [x] **Step 3.2.1:** For an empty environment with missing credentials or unconfigured/zero allowance, start no request or provider work and show an authorized operator a clear setup-required state without a retry action. Show Viewers a waiting-for-operator state unless a saved request already exists.
  2. [x] **Step 3.2.2:** Show queued/running progress and next-window waiting. When configured allowance is temporarily exhausted, show the saved request waiting for allowance without provider calls. Show safe eligible failure with Operator-only retry. Poll saved state at a bounded cadence and stop on completion, failure, environment change or disposal.
  3. [x] **Step 3.2.3:** Load and show the category table only after a saved snapshot is available; preserve the normal page behavior when a snapshot already exists.
  4. [x] **Step 3.2.4:** Update the relevant Wiki pages and their links per the scoped impact assessment below.
  5. [x] **Step 3.2.5:** Add focused API client and Web component tests for role-specific POST counts, setup-required versus allowance-wait presentation, Operator-only retry, bounded polling, cancellation and saved catalogue display.

**Dependencies:** Work Items 1 and 2.

**Acceptance:** Operators and Administrators can trigger only when eligible; only Operators can retry under ADR 003; Viewers never trigger. Missing credentials or unconfigured/zero allowance create no request or provider work and show an authorized operator a setup-required state with no retry action. Configured but temporarily exhausted allowance leaves an accepted request waiting without provider calls. Existing snapshots do not trigger first-load work. Saved progress survives navigation, waiting states are accurate and safe, polling is bounded, and completed saved categories appear in the table.

**Exit gate:** Acceptance is met, focused API and Web tests pass, relevant Wiki updates and navigation links are verified, and no unauthenticated or Viewer-triggered provider work is possible. No live provider call is required.

**Validation:** Run the focused API unit and Web unit test projects. Verify Viewer GET-only behavior, Operator/Administrator trigger and Operator-only retry behavior, no request and no retry action for missing credentials or unconfigured/zero allowance, waiting rather than new provider work for temporarily exhausted configured allowance, terminal-state polling stop, component disposal/environment-change cancellation, no-snapshot and existing-snapshot behavior, and safe error output. Run the relevant Application and Infrastructure checks from Work Items 1–2 as integration evidence; do not treat UI tests as proof of SQL durability.

**Commit plan:**
- **Strategy reference:** `CP-1`.
- **Normal post-validation boundary:** After this Work Item's acceptance, required tests, and Wiki-link checks pass.
- **Coherent content and purpose:** API/DTO/client/page changes, focused API/Web tests, and directly required Wiki updates deliver the complete operator-facing first-load flow.

## Execution guidance and validation

- **Evidence and assumptions:** The direct predecessor is Research v1 at [001-research-brief.md](001-research-brief.md). It reports static inspection only and identifies the historical failed-slot explanation as an unverified assumption. The feasibility assessment confirms the existing catalogue handler and guarded gateway are reusable, while the instrument request queue is category-bound and should not be repurposed without preserving its constraints. No implementation or runtime validation has occurred in this Plan phase.
- **Execution alignment scans:** No repository-wide alignment scan is required. Implement should inspect only the listed Market Categories request, schedule/status, API, Web, migration and test surfaces plus directly required Wiki pages. Exclude unrelated features and historical ADR/Plan rewrites. Finish when each Work Item's acceptance and exit gate is evidenced.
- **Useful checks:** Targeted commands suggested by the repository test strategy are `dotnet test test/TNC.Trading.Platform.Application/TNC.Trading.Platform.Application.UnitTests/TNC.Trading.Platform.Application.UnitTests.csproj`, `dotnet test test/TNC.Trading.Platform.Api/TNC.Trading.Platform.Api.UnitTests/TNC.Trading.Platform.Api.UnitTests.csproj`, and `dotnet test test/TNC.Trading.Platform.Web/TNC.Trading.Platform.Web.UnitTests/TNC.Trading.Platform.Web.UnitTests.csproj`. Run the Infrastructure IntegrationTests project with its documented Docker-backed SQL fixture. Tests must pass; validation requiring SQL is unavailable if the documented fixture cannot be provisioned. Do not substitute static inspection for the specified tests or use live IG.
- **Wiki-impact assessment:**

  | Work Item | Scoped Wiki decision |
  | --- | --- |
  | 1 | Update `docs/wiki/architecture.md` to describe the distinct or safely generalized durable initial-catalogue request and collector boundary; update `docs/wiki/runtime-behavior.md` for saved request processing and retention behavior. Update `docs/wiki/testing-and-quality.md` to include SQL persistence/idempotency coverage. No change to `docs/wiki/operator-guide.md` or `docs/wiki/api-reference.md` in this item because user-facing workflow and endpoint are delivered in Work Item 3. |
  | 2 | Update `docs/wiki/runtime-behavior.md` for configuration-related slot handling and due-now status, and `docs/wiki/operator-guide.md` for operator-visible waiting/status guidance. Update `docs/wiki/testing-and-quality.md` with cause-specific retry and status-boundary coverage. No change to `docs/wiki/architecture.md` or `docs/wiki/api-reference.md`; the established architecture and API contract do not change in this item. |
  | 3 | Update `docs/wiki/api-reference.md` for the trigger and saved-state contract, `docs/wiki/operator-guide.md` for first-load, Viewer, waiting and retry behavior, and `docs/wiki/runtime-behavior.md` for the complete state flow. Update `docs/wiki/testing-and-quality.md` with API and Web coverage. No additional architecture change beyond Work Item 1. |

  These edits target existing Wiki pages, so `docs/wiki/README.md` navigation needs no change unless the implementation adds a new page. This Plan changes no product retention or audit policy and introduces no separate audit event; preserve request/history records and document their behavior in `runtime-behavior.md`. Before marking the Plan complete, verify changed-page links and the stated no-change decisions against the delivered behavior.
- **Safety and recovery:** Do not call IG directly from GET or Web. Each actual provider call must remain inside existing schedule, environment and allowance guards; preserve spent allowance and last-good snapshots on failure. Keep safe browser-visible errors. A schema upgrade must be exercised through the existing SQL integration fixture. Any incompatible migration, changed ADR condition or need for a new external effect requires engineer-directed Plan resolution before that effect.
- **Questions and handoff:** No unresolved engineer decision remains in the inspected Research v1 or ADR convention. The durable request remains Proposed in ADR 005 v1 until the qualifying deliberate Implement invocation and separately guarded recording. Next manual action, after the exact Plan is saved and assessed ready, is deliberate RPIR Implement invocation with this physical Plan.
- **Plan readiness assurance:** RPIR Stage Assurance first identified a Work Item 3 deliverability gap: missing credentials or unconfigured/zero allowance needed to remain distinct from temporarily exhausted configured allowance, with no request/provider work or retry action for missing setup. The coordinator revised Work Item 3 and its validation criteria. RPIR Stage Assurance then rechecked the revised, saved Plan v1 and confirmed the gap is resolved; it found no further deliverability issue. The assessment covered ADR bindings, authority boundaries, acceptance and test gates, checkpoint dispositions, Wiki impact, lineage and handoff. No build, test or runtime validation was performed. This advisory assessment is not Plan approval or a phase transition.

## Identity and lineage

- **Receiving entry and exact subject:** Deliberate RPIR Plan invocation for “Market categories first-load download,” receiving the inspected physical Research v1. The attachment was only a locator and matched the physical predecessor. The invocation signs off Research for planning only.
- **Subject and Plan version:** Market categories first-load download, Plan v1, `docs/copilot/002-market-categories-first-load/002-implementation-plan.md`.
- **Direct predecessor:** [Research v1](001-research-brief.md), same-folder direct predecessor. It records engineer-confirmed first-load scope and selected durable request, waiting-window, and Operator/Administrator choices.
- **Provenance:** Original Research provenance is recorded in Research v1. This Plan invocation was received in the current Copilot app session; no further source locator is asserted.
- **Physical output:** Plan v1 saved at the path above and read back after the Work Item 3 clarification and assurance reconciliation. The final assurance outcome is recorded above.
- **Authority:** A later deliberate Implement request with this inspected Plan can authorize only the bounded Work Items, their validation, existing Plan-marker tracking, and the unchanged `CP-1` checkpoints. It does not authorize live-provider validation, unrelated changes, branch operations, publication, or phase acceptance.
