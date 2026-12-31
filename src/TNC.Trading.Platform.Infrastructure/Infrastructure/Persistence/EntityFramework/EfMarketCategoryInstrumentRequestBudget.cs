using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

internal sealed class EfMarketCategoryInstrumentRequestBudget(
    EfMarketCategoryInstrumentCycleStore cycleStore,
    TimeProvider timeProvider,
    IMarketCategoryInstrumentScheduleGuard? scheduleGuard = null,
    IMarketCategoryInstrumentCollectionRequestStore? requestStore = null) : IMarketCategoryInstrumentRequestBudget
{
    public async Task<bool> IsExecutionContextStillActiveAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken)
    {
        if (context.ScheduleCancellationToken.IsCancellationRequested
            || context.ScheduleWindowEndUtc is { } windowEnd && timeProvider.GetUtcNow().ToUniversalTime() >= windowEnd)
        {
            return false;
        }

        if (context.CategoryCode is not null || context.RequestClaim is not null)
        {
            return scheduleGuard is not null && (await cycleStore.CheckInstrumentCallAsync(
                environment, context, scheduleGuard, false, cancellationToken).ConfigureAwait(false)).DeadlineUtc is not null;
        }

        return context.ScheduleRevision > 0 && scheduleGuard is not null
            ? await scheduleGuard.IsStillActiveAsync(environment, context, cancellationToken).ConfigureAwait(false)
            : true;
    }

    public async Task<DateTimeOffset?> TryAdmitInstrumentCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) =>
        (await AdmitInstrumentCallAsync(environment, context, cancellationToken).ConfigureAwait(false)).DeadlineUtc;

    public Task<MarketCategoryInstrumentCallAdmission> AdmitInstrumentCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) =>
        scheduleGuard is null ? Task.FromResult(new MarketCategoryInstrumentCallAdmission(null, MarketCategoryInstrumentFailureCategory.LeaseLost))
            : cycleStore.CheckInstrumentCallAsync(environment, context, scheduleGuard, true, cancellationToken);

    public Task<bool> RecordDiscoveredPageCountAsync(
        MarketCategoryInstrumentRequestBudgetContext context, int pageCount, CancellationToken cancellationToken) =>
        context.RequestClaim is { } claim
            ? requestStore?.RecordPageCountAsync(claim, pageCount, cancellationToken) ?? Task.FromResult(false)
            : Task.FromResult(true);

    public async Task<bool> TryReserveAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken)
    {
        if (context.CategoryCode is not null || context.RequestClaim is not null)
        {
            return await TryAdmitInstrumentCallAsync(environment, context, cancellationToken).ConfigureAwait(false) is not null;
        }

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        if (context.ScheduleCancellationToken.IsCancellationRequested
            || context.ScheduleWindowEndUtc is { } windowEnd && nowUtc >= windowEnd)
        {
            return false;
        }

        if (!await IsExecutionContextStillActiveAsync(environment, context, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (context.IsManualOperation)
        {
            return await cycleStore.TryConsumeManualRequestBudgetAsync(
                environment,
                context.TradingDay,
                context.ScheduledSlot,
                context.ScheduleRevision,
                nowUtc,
                context.ScheduleWindowEndUtc ?? DateTimeOffset.MinValue,
                1,
                cancellationToken,
                context.InitialCatalogueClaim is null ? null : context,
                scheduleGuard).ConfigureAwait(false);
        }

        return await ReserveScheduledCycleCallAsync(environment, context, nowUtc, cancellationToken).ConfigureAwait(false) is null;
    }

    public async Task<MarketCategoryInstrumentFailureCategory?> ReserveScheduledCatalogueCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken)
    {
        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        if (!await IsExecutionContextStillActiveAsync(environment, context, cancellationToken).ConfigureAwait(false))
        {
            return MarketCategoryInstrumentFailureCategory.ScheduleClosed;
        }

        return await ReserveScheduledCycleCallAsync(environment, context, nowUtc, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MarketCategoryInstrumentFailureCategory?> ReserveScheduledCycleCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (!await cycleStore.TryRenewLeaseAsync(
                environment,
                context.TradingDay,
                context.ScheduledSlot,
                context.LeaseOwner,
                context.LeaseFence,
                nowUtc,
                TimeSpan.FromMinutes(2),
                cancellationToken,
                context.ScheduleWindowEndUtc).ConfigureAwait(false))
        {
            return MarketCategoryInstrumentFailureCategory.LeaseLost;
        }

        return await cycleStore.ReserveCycleBudgetAsync(
            environment,
            context.TradingDay,
            context.ScheduledSlot,
            context.LeaseOwner,
            context.LeaseFence,
            nowUtc,
            1,
            cancellationToken,
            context.ScheduleWindowEndUtc).ConfigureAwait(false);
    }

    public async Task<MarketCategoryInstrumentFailureCategory?> CheckFitAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        long freshAttemptCost,
        long remainingAttemptCost,
        CancellationToken cancellationToken)
    {
        if ((context.CategoryCode is not null || context.RequestClaim is not null) && scheduleGuard is not null)
        {
            var admission = await cycleStore.CheckInstrumentCallAsync(
                environment, context, scheduleGuard, false, cancellationToken).ConfigureAwait(false);
            if (admission.Denial is { } denial)
            {
                return denial;
            }
        }
        else if (!await IsExecutionContextStillActiveAsync(environment, context, cancellationToken).ConfigureAwait(false))
        {
            return MarketCategoryInstrumentFailureCategory.ScheduleClosed;
        }

        var reason = await cycleStore.CheckDailyRequestBudgetFitAsync(
            environment,
            context.TradingDay,
            freshAttemptCost,
            remainingAttemptCost,
            cancellationToken,
            context.InitialCatalogueClaim?.BrokerEnvironmentId).ConfigureAwait(false);
        return context.ScheduleCancellationToken.IsCancellationRequested
            || context.ScheduleWindowEndUtc is { } windowEnd && timeProvider.GetUtcNow().ToUniversalTime() >= windowEnd
            ? MarketCategoryInstrumentFailureCategory.ScheduleClosed
            : reason;
    }
}
