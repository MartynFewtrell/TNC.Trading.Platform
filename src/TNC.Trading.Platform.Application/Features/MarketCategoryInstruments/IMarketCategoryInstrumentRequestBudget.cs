using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Reserves one provider HTTP call against the active collection cycle's durable allowance.</summary>
internal interface IMarketCategoryInstrumentRequestBudget
{
    Task<bool> IsExecutionContextStillActiveAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken) =>
        Task.FromResult(!context.ScheduleCancellationToken.IsCancellationRequested);

    /// <summary>Checks full-day fit and current remaining allowance without charging a request.</summary>
    Task<MarketCategoryInstrumentFailureCategory?> CheckFitAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        long freshAttemptCost,
        long remainingAttemptCost,
        CancellationToken cancellationToken);

    Task<bool> TryReserveAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken);

    /// <summary>Reserves a scheduled catalogue call, retaining the cause of any budget denial.</summary>
    async Task<MarketCategoryInstrumentFailureCategory?> ReserveScheduledCatalogueCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) =>
        await TryReserveAsync(environment, context, cancellationToken).ConfigureAwait(false)
            ? null : MarketCategoryInstrumentFailureCategory.AllowanceExceeded;

    /// <summary>Charges a call and returns the deadline of that admission, not a cached claim expiry.</summary>
    async Task<DateTimeOffset?> TryAdmitInstrumentCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken) =>
        await TryReserveAsync(environment, context, cancellationToken).ConfigureAwait(false)
            ? context.ScheduleWindowEndUtc ?? DateTimeOffset.MaxValue : null;

    async Task<MarketCategoryInstrumentCallAdmission> AdmitInstrumentCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) =>
        await TryAdmitInstrumentCallAsync(environment, context, cancellationToken).ConfigureAwait(false) is { } deadline
            ? new(deadline, null)
            : new(null, MarketCategoryInstrumentFailureCategory.AllowanceExceeded);

    Task<bool> RecordDiscoveredPageCountAsync(
        MarketCategoryInstrumentRequestBudgetContext context, int pageCount, CancellationToken cancellationToken) =>
        Task.FromResult(context.RequestClaim is null);
}

internal readonly record struct MarketCategoryInstrumentCallAdmission(
    DateTimeOffset? DeadlineUtc, MarketCategoryInstrumentFailureCategory? Denial);
