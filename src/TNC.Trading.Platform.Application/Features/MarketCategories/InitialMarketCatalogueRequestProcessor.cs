using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed class InitialMarketCatalogueRequestProcessor(
    IAppliedBrokerEnvironmentContextResolver environmentResolver,
    IInitialMarketCatalogueRequestStore store,
    InitialMarketCatalogueSetup setup,
    PlatformConfigurationService configurationService,
    MarketCategoryInstrumentSchedulePolicy schedulePolicy,
    IMarketCategoryInstrumentClock clock,
    IMarketCategoryInstrumentRequestBudget budget,
    RefreshMarketCategoriesHandler refreshHandler) : IInitialMarketCatalogueRequestProcessor
{
    // Session plus catalogue. An unauthorized replay is independently guarded and charged per call.
    private const int MinimumCallCount = 2;

    public async Task ProcessNextAsync(CancellationToken cancellationToken)
    {
        InitialMarketCatalogueClaim? claim = null;
        var applied = await environmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (!MarketCategoryInstrumentEnvironment.TryGetSupported(applied, out var kind))
        {
            return;
        }

        try
        {
            claim = await store.ClaimAsync(applied, kind, cancellationToken).ConfigureAwait(false);
            if (claim is not null)
            {
                var (state, nextWindow, failure) = await ProcessClaimAsync(applied, kind, claim, cancellationToken).ConfigureAwait(false);
                await store.FinishAsync(claim, state, nextWindow, failure, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (MarketCategoryInstrumentEnvironmentChangedException)
        {
            if (claim is not null)
            {
                await store.FinishAsync(claim, InitialMarketCatalogueState.Queued, null, null, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (InitialMarketCatalogueClaimLostException) when (claim is not null)
        {
            // Scheduled/manual refresh may have won, or this lease expired. Finish only if still owned.
            await store.FinishAsync(claim, InitialMarketCatalogueState.Queued, null, null, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<(InitialMarketCatalogueState State, DateTimeOffset? NextWindow, MarketCategoriesFailureCategory? Failure)> ProcessClaimAsync(
        AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind, InitialMarketCatalogueClaim claim, CancellationToken cancellationToken)
    {
        var frequency = await setup.ReadConfiguredFrequencyAsync(applied.BrokerEnvironmentId, kind, cancellationToken).ConfigureAwait(false);
        if (frequency is null)
        {
            return (InitialMarketCatalogueState.WaitingForSetup, null, null);
        }

        var configuration = await configurationService.GetRuntimeAsync(null, kind, cancellationToken).ConfigureAwait(false);
        var schedule = configuration.TradingSchedule;
        var scheduleRequest = new MarketCategoryInstrumentScheduleRequest(true, true, kind, schedule, frequency, null);
        var decision = schedulePolicy.Evaluate(scheduleRequest);
        var now = clock.GetUtcNow().ToUniversalTime();

        (InitialMarketCatalogueState, DateTimeOffset?, MarketCategoriesFailureCategory?) WindowWait()
        {
            var current = schedulePolicy.Evaluate(scheduleRequest);
            if (current.IsDue)
            {
                // A configuration change can invalidate the old guard without closing the window.
                return (InitialMarketCatalogueState.Queued, null, null);
            }

            var hasNextWindow = current.BlockReason == MarketCategoryInstrumentScheduleBlockReason.ScheduleInactive
                && (schedulePolicy.GetNextEffectiveTradingDay(schedule) is not null
                    || current.TradingDay is { } today
                    && schedulePolicy.GetWindowStartUtc(schedule, today) > clock.GetUtcNow());
            return (InitialMarketCatalogueState.WaitingForWindow, hasNextWindow ? schedulePolicy.GetNextWakeUpUtc(schedule, 1) : null, null);
        }

        if (!decision.IsDue || decision.TradingDay is not { } day || decision.SlotIndex is not { } slot
            || decision.EffectiveUpdatesPerDay is not { } updates
            || schedulePolicy.GetWindowEndUtc(schedule, day) is not { } windowEnd || windowEnd <= now)
        {
            return WindowWait();
        }

        var deadline = claim.ExpiresAtUtc < windowEnd ? claim.ExpiresAtUtc : windowEnd;
        if (now >= deadline)
        {
            return (InitialMarketCatalogueState.Queued, null, null);
        }

        using var deadlineCancellation = clock.CreateDeadlineCancellationSource(deadline - now);
        using var executionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadlineCancellation.Token);
        var context = new MarketCategoryInstrumentRequestBudgetContext(
            day, slot, claim.Fence, 0, executionCancellation.Token, windowEnd,
            MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(schedule), updates, applied.EndpointProfile,
            IsManualOperation: true, BrokerEnvironmentId: claim.BrokerEnvironmentId, CallDeadlineUtc: deadline,
            InitialCatalogueClaim: claim);

        try
        {
            var denial = await budget.CheckFitAsync(kind, context, MinimumCallCount, MinimumCallCount, executionCancellation.Token)
                .ConfigureAwait(false);
            if (denial is not null)
            {
                return denial switch
                {
                    MarketCategoryInstrumentFailureCategory.AllowanceUnavailable or MarketCategoryInstrumentFailureCategory.AllowanceZero =>
                        (InitialMarketCatalogueState.WaitingForSetup, null, null),
                    MarketCategoryInstrumentFailureCategory.AllowanceTooSmall =>
                        (InitialMarketCatalogueState.WaitingForSetup, null, MarketCategoriesFailureCategory.AllowanceTooSmall),
                    MarketCategoryInstrumentFailureCategory.AllowanceExceeded =>
                        (InitialMarketCatalogueState.WaitingForAllowance, null, null),
                    MarketCategoryInstrumentFailureCategory.ScheduleClosed => WindowWait(),
                    _ => (InitialMarketCatalogueState.Queued, null, null)
                };
            }

            if (!await store.MarkRunningAsync(claim, executionCancellation.Token).ConfigureAwait(false))
            {
                return (InitialMarketCatalogueState.Queued, null, null);
            }

            var response = await refreshHandler.HandleAsync(new(ManualBudgetContext: context, ManualBrokerEnvironment: kind), cancellationToken)
                .ConfigureAwait(false);
            if (response.Outcome is MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.AllowanceExceeded })
            {
                var stillConfigured = await setup.ReadConfiguredFrequencyAsync(applied.BrokerEnvironmentId, kind, cancellationToken)
                    .ConfigureAwait(false);
                return stillConfigured?.ApprovedNonTradingDailyRequestAllowance switch
                {
                    null => (InitialMarketCatalogueState.WaitingForSetup, null, null),
                    < MinimumCallCount => (InitialMarketCatalogueState.WaitingForSetup, null, MarketCategoriesFailureCategory.AllowanceTooSmall),
                    _ => (InitialMarketCatalogueState.WaitingForAllowance, null, null)
                };
            }

            return response.Outcome switch
            {
                MarketCategoriesRefreshOutcome.Saved => (InitialMarketCatalogueState.Completed, null, null),
                MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.ScheduleClosed } => WindowWait(),
                MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.UnsupportedEnvironment } =>
                    (InitialMarketCatalogueState.WaitingForSetup, null, null),
                MarketCategoriesRefreshOutcome.Failed failed => (InitialMarketCatalogueState.Failed, null, failed.Category),
                _ => throw new InvalidOperationException("Unexpected market category refresh outcome.")
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadlineCancellation.IsCancellationRequested)
        {
            return clock.GetUtcNow() >= windowEnd ? WindowWait() : (InitialMarketCatalogueState.Queued, null, null);
        }
    }
}
