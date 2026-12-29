using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Reconciles and processes at most one durable request in a scoped tick.</summary>
internal sealed class MarketCategoryInstrumentRequestProcessor(
    PlatformConfigurationService configurationService,
    IAppliedBrokerEnvironmentContextResolver appliedEnvironmentResolver,
    IMarketCategoryInstrumentFrequencyReader frequencyReader,
    IMarketCategoryInstrumentCollectionRequestStore requestStore,
    MarketCategoryInstrumentSchedulePolicy schedulePolicy,
    IMarketCategoryInstrumentRequestBudget budget,
    IMarketCategoryInstrumentsGateway gateway,
    IMarketCategoryInstrumentSnapshotWriter publisher,
    MarketCategoryInstrumentRetryPolicy retryPolicy,
    IMarketCategoryInstrumentClock clock) : IMarketCategoryInstrumentRequestProcessor
{
    private static readonly TimeSpan ActiveRecheck = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ConfigurationRecheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    public async Task<DateTimeOffset> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (!MarketCategoryInstrumentCycleCoordinator.IsSupportedAppliedEnvironment(applied, out var environment)
            || applied is null)
        {
            return clock.GetUtcNow().Add(ConfigurationRecheck);
        }

        var configuration = await configurationService.GetRuntimeAsync(null, environment, cancellationToken).ConfigureAwait(false);
        var schedule = configuration.TradingSchedule;
        var frequency = await frequencyReader.ReadAsync(environment, cancellationToken).ConfigureAwait(false);
        await requestStore.ReconcileAsync(applied.BrokerEnvironmentId, environment, cancellationToken).ConfigureAwait(false);
        var decision = schedulePolicy.Evaluate(new(true, true, environment, schedule, frequency, null));
        if (!decision.IsDue && decision.BlockReason != MarketCategoryInstrumentScheduleBlockReason.ScheduleInactive)
        {
            return clock.GetUtcNow().Add(ConfigurationRecheck);
        }

        var claim = await requestStore.ClaimAsync(applied.BrokerEnvironmentId, environment,
            Guid.NewGuid(), LeaseDuration, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (!decision.IsDue || decision.TradingDay is not { } day || decision.SlotIndex is not { } slot
            || decision.EffectiveUpdatesPerDay is not { } updates
            || schedulePolicy.GetWindowEndUtc(schedule, day) is not { } end || now >= end)
        {
            // Reevaluate with the current clock; if the opening arrived while claiming, requeue
            // so the next tick can use a fresh schedule and lease context.
            var current = schedulePolicy.Evaluate(new(true, true, environment, schedule, frequency, null));
            var wake = current.IsDue ? now.Add(ActiveRecheck) : schedulePolicy.GetNextWakeUpUtc(schedule, 1);
            if (claim is not null)
            {
                await requestStore.ReleaseAsync(claim,
                    current.IsDue ? MarketCategoryInstrumentRequestState.Queued : MarketCategoryInstrumentRequestState.WaitingForWindow,
                    wake, current.IsDue ? null : "WindowClosed", cancellationToken).ConfigureAwait(false);
            }
            return wake;
        }

        if (claim is null)
        {
            return now.Add(ActiveRecheck);
        }

        using var deadline = clock.CreateDeadlineCancellationSource(end - now);
        var admission = new MarketCategoryInstrumentRequestBudgetContext(day, slot, claim.Owner, claim.Fence,
            deadline.Token, end, MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(schedule), updates,
            applied.EndpointProfile, RequestClaim: claim, CategoryCode: claim.CategoryCode,
            CategorySnapshotRevision: claim.CategorySnapshotRevision);
        var started = clock.GetUtcNow();
        var result = await gateway.CollectCompleteAsync(environment, claim.CategoryCode, admission, cancellationToken)
            .ConfigureAwait(false);
        var failure = result is MarketCategoryInstrumentCollectionResult.Failed failed
            ? failed.Failure : new MarketCategoryInstrumentFailure(MarketCategoryInstrumentFailureCategory.ScheduleClosed, false);

        if (result is MarketCategoryInstrumentCollectionResult.Complete complete)
        {
            using var publication = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
            try
            {
                if (await budget.IsExecutionContextStillActiveAsync(environment, admission, publication.Token).ConfigureAwait(false))
                {
                    var missing = MarketCategoryInstrumentCycleCoordinator.CountMissingOptionalValues(complete.Collection.Instruments);
                    await publisher.SaveCompleteAsync(complete.Collection,
                        new(Guid.NewGuid(), environment, applied.EndpointProfile, claim.CategoryCode,
                            claim.CategorySnapshotRevision, day, slot, updates, clock.GetUtcNow(), complete.Collection.Metadata,
                            new(missing == 0 ? MarketCategoryInstrumentDataQualityStatus.CompleteValidated
                                : MarketCategoryInstrumentDataQualityStatus.CompleteValidatedWithOptionalValuesMissing,
                                complete.Collection.Instruments.Count, missing),
                            claim.Owner, claim.Fence, end, admission), publication.Token).ConfigureAwait(false);
                    return clock.GetUtcNow().Add(ActiveRecheck);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // Release using the host token, not the expired provider/publication deadline.
            }
            catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested)
            {
                if (await budget.IsExecutionContextStillActiveAsync(environment, admission, cancellationToken).ConfigureAwait(false))
                {
                    failure = new(MarketCategoryInstrumentFailureCategory.InvalidCollection, false);
                }
            }
        }

        now = clock.GetUtcNow();
        var tomorrow = schedulePolicy.GetNextEffectiveTradingDay(schedule);
        var opening = now >= end ? schedulePolicy.GetNextWakeUpUtc(schedule, 1)
            : tomorrow is { } next ? schedulePolicy.GetWindowStartUtc(schedule, next) ?? now.Add(ConfigurationRecheck)
                : now.Add(ConfigurationRecheck);
        var fullWindow = false;
        if (failure.Category == MarketCategoryInstrumentFailureCategory.ScheduleClosed && now >= end
            && schedulePolicy.GetWindowStartUtc(schedule, day) is { } start
            && started >= start && started - start <= ActiveRecheck)
        {
            var current = await configurationService.GetRuntimeAsync(null, environment, cancellationToken).ConfigureAwait(false);
            var currentFrequency = await frequencyReader.ReadAsync(environment, cancellationToken).ConfigureAwait(false);
            fullWindow = MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(current.TradingSchedule) == admission.ScheduleRevision
                && currentFrequency.ForTradingDay(day) == updates;
        }

        var disposition = retryPolicy.GetRequestDisposition(failure, claim.TransientFailureCount, now, end, opening, fullWindow);
        await requestStore.ReleaseAsync(claim, disposition.State, disposition.EligibleAtUtc, disposition.Reason,
            cancellationToken, recordTransientFailure: MarketCategoryInstrumentRetryPolicy.IsProviderTransient(failure))
            .ConfigureAwait(false);
        return disposition.Reason is nameof(MarketCategoryInstrumentFailureCategory.AllowanceUnavailable)
            or nameof(MarketCategoryInstrumentFailureCategory.AllowanceZero)
            or nameof(MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment)
            ? now.Add(ConfigurationRecheck) : now.Add(ActiveRecheck);
    }
}
