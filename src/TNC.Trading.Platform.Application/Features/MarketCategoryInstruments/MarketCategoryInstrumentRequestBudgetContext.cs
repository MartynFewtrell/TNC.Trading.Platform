using TNC.Trading.Platform.Application.Features.MarketCategories;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Lease identity required to reserve provider calls from the durable per-environment allowance.</summary>
internal sealed record MarketCategoryInstrumentRequestBudgetContext(
    DateOnly TradingDay,
    int ScheduledSlot,
    Guid LeaseOwner,
    long LeaseFence,
    CancellationToken ScheduleCancellationToken = default,
    DateTimeOffset? ScheduleWindowEndUtc = null,
    long ScheduleRevision = 0,
    int EffectiveUpdatesPerDay = 1,
    string? AppliedEndpointProfile = null,
    bool IsManualOperation = false,
    MarketCategoryInstrumentRequestClaim? RequestClaim = null,
    string? CategoryCode = null,
    long? CategorySnapshotRevision = null,
    int? CategoryAttempt = null,
    Guid? BrokerEnvironmentId = null,
    DateTimeOffset? CallDeadlineUtc = null,
    InitialMarketCatalogueClaim? InitialCatalogueClaim = null);
