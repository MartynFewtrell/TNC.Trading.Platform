# Research brief: Market categories first-load download

## Answer and scope

- **Current understanding (engineer-confirmed):** On a fresh install, once IG credentials and the approved daily non-trading request allowance are saved, opening Market Categories should start the initial category download instead of telling the operator to wait until tomorrow. The page should say the download is pending, the result should be saved to SQL Server, and the page should then show the categories.
- **Scope (engineer-confirmed):** First load only, meaning no category snapshot has been saved for the applied environment. If categories already exist, the normal refresh schedule is unchanged. If configuration or allowance is missing, opening the page does not start a download.
- **Answer:** This is feasible by reusing the durable-request pattern from the last Market Categories delivery (ADRs 001–003). Two existing defects also need fixing, otherwise the operator still sees "tomorrow":
  1. A scheduled slot that fails because configuration was incomplete is recorded as observed, so with the default of one update a day, the next attempt is tomorrow.
  2. The status endpoint reports the *next slot boundary* rather than "due now", so with one update a day it always shows tomorrow's start time.
- **Provenance:** Deliberate `rpir-research` invocation in the RPIR Research role, with the objective supplied in the invocation. Prior work inspected: [001 Research brief](../001-market-categories-current-state/001-research-brief.md), [ADR 002](../../adr/002-market-category-collection-admission.md), [ADR 003](../../adr/003-market-category-preview-and-status.md), commit `96c7ab8`.

## Intent and discovery

- **Acknowledgment:** The engineer confirmed the readback ("That captures the scope"). Stale-but-existing catalogues are excluded.

## Evidence and reasoning

| Fact or observation | Source | Relevance / limitation |
| --- | --- | --- |
| The category catalogue is downloaded only as the prerequisite of a due scheduled slot | `MarketCategoryInstrumentCycleCoordinator.ExecuteDueCycleAsync`, `RefreshCategoryPrerequisiteAsync` | No on-demand route exists in the background worker |
| A failed prerequisite completes the cycle as `Failed` | `ExecuteDueCycleAsync` (`CompleteCycleAsync(..., "Failed")`) | That slot then counts as observed |
| Only `Running` or `Pending` cycles are ignored as progress | `EfMarketCategoryInstrumentCycleStore.GetLatestProgressAsync` | A `Failed` slot blocks the rest of that slot (`SlotAlreadyObserved`) |
| Default frequency is one update a day | `EfMarketCategoryInstrumentFrequencyStore.InitializeDefaultAsync` (`CurrentUpdatesPerDay = 1`) | One failed slot equals the whole day |
| Missing credentials fail as `UnsupportedEnvironment`; missing allowance fails reservation as `AllowanceExceeded` | `IgMarketCategoriesGateway.GetCoreAsync`, `ReserveRequestAsync`; `EfMarketCategoryInstrumentCycleStore.CheckDailyRequestBudgetFitAsync` | Both are non-retryable in `ToFailure`, so a fresh install burns today's slot before setup is finished |
| `GetNextWakeUpUtc` returns the next slot boundary; with one slot it returns the next trading day's start | `MarketCategoryInstrumentSchedulePolicy.GetNextWakeUpUtc` | Explains "Next scheduled check: tomorrow" even when the slot is due |
| Page shows "No saved market categories are available yet" and never triggers work | `MarketCategories.razor`, `MarketCategoriesPagePresenter.LoadAsync` | Needs a trigger, pending state and polling |
| A synchronous Operator `POST /api/platform/market-categories/refresh` exists but the Web UI does not call it | `MarketCategoryInstrumentEndpoints.RefreshMarketCategoriesAsync`, `RefreshMarketCategoriesManuallyHandler`, `PlatformApiClient.RefreshMarketCategoriesAsync` | Reusable for the provider call, schedule guard and allowance; but it is bound to the HTTP request lifetime |
| Instrument preview uses a durable SQL request, Operator-only POST, background processing, saved state in GET responses, and bounded UI polling | ADR 001, ADR 003; `RequestMarketCategoryInstrumentCollectionHandler`, `MarketCategoryInstrumentRequestProcessor`, `MarketCategoryInstrumentsPagePresenter` (`CanPreview`, `CanPoll`, `WaitForPollAsync`) | This is the "similar behaviour" to mirror |
| Collection is limited to the trading window and the shared daily allowance | ADR 002 | An initial download outside the window must wait |

### Patterns and options

- **A. Durable catalogue request (recommended):** Add a single, environment-scoped "initial catalogue" request to SQL. An Operator opening the page with no snapshot sends an idempotent POST. The collector's queued loop calls `RefreshMarketCategoriesHandler` with a manual budget context, which already handles the schedule guard, allowance and `ReplaceManualScheduledAsync`. Saved request state is returned in `GET /market-categories`, and the page polls until a snapshot exists. This mirrors ADRs 001 and 003, survives page close, and is safe with multiple hosts.
- **B. Call the existing synchronous refresh from the page:** Least code. However, the page blocks on IG, the work is cancelled if the browser leaves, there is no durable "pending" state, and Viewers cannot trigger it. It is inconsistent with ADR 003, which rejects doing provider work inside interactive reads.
- **C. Fix slot consumption only:** Do not mark a slot as observed when the prerequisite fails for configuration reasons (`UnsupportedEnvironment`, unset or zero allowance). Within the window, the scheduled cycle would then retry within about 30 seconds of setup. This is needed with A or B but has no explicit "pending" message or page trigger on its own.

### Assumptions and risks

- **Assumption:** The first scheduled slot ran before setup finished and failed. This is consistent with the code but has not been observed in a running system. The route to confirm it is the `InstrumentCollectionCycleStates` row for today, or the collector's "Instrument collector tick" log.
- **Risk:** Option A adds a new request kind next to the per-category queue. Keep it distinct, or extend the request entity with a nullable category, to avoid changing the per-category admission rules.
- **Risk:** The catalogue download spends shared allowance (session plus one request, with a possible replay), as ADR 002 requires.

### ADR inputs and remaining gaps

- **Readiness evidence:** The mechanism is supported by existing components: the handler, budget context, schedule guard, collector loop, request store pattern and presenter polling. No essential feasibility gap remains. Runtime confirmation of the slot-consumption cause is a residual fact; it tests fix C and can be checked as described above.
- **Architectural choices:**
  1. **Trigger and execution model:** **Engineer selected A, a durable saved catalogue request** (the recommendation). An Operator opening the page with no snapshot sends an idempotent POST. The request is saved in SQL and run by the background collector through `RefreshMarketCategoriesHandler`, and the page polls the saved state. Not selected: the page calling the synchronous refresh endpoint. This changes the API contract and background processing, so the Plan needs a new ADR linked to ADRs 001 and 003.
  2. **Behaviour outside the trading window:** **Engineer selected waiting for the next trading window** (the recommendation). The request is saved and the page shows it as pending with the next opening time. This keeps [ADR 002](../../adr/002-market-category-collection-admission.md) "Trading window" unchanged, so no new ADR is needed for this choice. Not selected: downloading outside the window, which would have changed ADR 002.
  3. **Who can trigger:** **Engineer selected Operators and Administrators only** (the recommendation). This keeps [ADR 003](../../adr/003-market-category-preview-and-status.md) "Preview and retry authority" unchanged, so no new ADR is needed. A Viewer opening an empty page sees "Waiting for an operator to start the download", or the pending state if a request already exists. Not selected: letting Viewers trigger the download.
- **Routine (no ADR):** Fix C and the status "due now" display are architecture-preserving repairs.

## Recommendation and validation

- **Recommended approach:** A + C + a status display fix.
  1. Add a durable initial-catalogue request: an Operator POST that is idempotent and returns the saved state, processed by `MarketCategoryInstrumentCollector.RunQueuedAsync` through `RefreshMarketCategoriesHandler`.
  2. Stop configuration-caused prerequisite failures from consuming the slot.
  3. When the current slot is due and unobserved, report "due now" in `GetMarketCategoryInstrumentStatusHandler` instead of the next boundary.
  4. On the page, show "Downloading market categories…" (queued or running), "Waiting for the trading window opening at …" or "Waiting for allowance" (waiting), or a safe failure with an Operator retry. Poll at a bounded cadence and load the table once `HasSavedSnapshot` is true.
- **Checks:** Static code inspection only. No build, tests or runtime were run.
- **Questions:** None remaining. All three choices are settled.

## Identity, physical outcome and next action

- **Subject and version:** Market categories first-load download, Research v1.
- **Lifecycle folder:** `docs/copilot/002-market-categories-first-load/`.
- **Physical brief:** `docs/copilot/002-market-categories-first-load/001-research-brief.md`.
- **Transition:** Select RPIR Plan and send a Plan request with this brief.
