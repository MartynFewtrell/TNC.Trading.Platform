using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal interface IMarketCategoryInstrumentCollectionRequestStore
{
    Task<IReadOnlyList<MarketCategoryInstrumentSavedStatus>> ReadSavedAsync(Guid environmentId,
        string? categoryCode, CancellationToken cancellationToken);
    Task<MarketCategoryInstrumentCollectionCommandResult> RequestCollectionAsync(Guid environmentId,
        BrokerEnvironmentKind environment, string categoryCode, long? failedRequestId, string requestedBy,
        CancellationToken cancellationToken);

    Task<MarketCategoryInstrumentQueuedRequest?> EnqueuePreviewAsync(Guid environmentId, BrokerEnvironmentKind environment,
        string categoryCode, string requestedBy, CancellationToken cancellationToken);

    Task<MarketCategoryInstrumentQueuedRequest?> RetryAsync(Guid environmentId, BrokerEnvironmentKind environment,
        string categoryCode, long failedRequestId, string requestedBy, CancellationToken cancellationToken);

    Task<int> ReconcileAsync(Guid environmentId, BrokerEnvironmentKind environment, CancellationToken cancellationToken);

    Task<MarketCategoryInstrumentRequestClaim?> ClaimAsync(Guid environmentId, BrokerEnvironmentKind environment,
        Guid owner, TimeSpan leaseDuration, CancellationToken cancellationToken);

    Task<MarketCategoryInstrumentRequestClaim?> RenewAsync(MarketCategoryInstrumentRequestClaim claim,
        TimeSpan leaseDuration, CancellationToken cancellationToken);

    Task<bool> RecordPageCountAsync(MarketCategoryInstrumentRequestClaim claim, int pageCount,
        CancellationToken cancellationToken);

    /// <summary>Releases a live claim with a safe policy reason, optionally recording a provider failure in the same transition.</summary>
    Task<bool> ReleaseAsync(MarketCategoryInstrumentRequestClaim claim, MarketCategoryInstrumentRequestState state,
        DateTimeOffset eligibleAtUtc, string? safeReason, CancellationToken cancellationToken, bool recordTransientFailure = false);
}
