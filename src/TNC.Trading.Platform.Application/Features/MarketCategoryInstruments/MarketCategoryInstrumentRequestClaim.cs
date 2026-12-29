using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed record MarketCategoryInstrumentRequestClaim(
    Guid BrokerEnvironmentId,
    BrokerEnvironmentKind Environment,
    long RequestId,
    string CategoryCode,
    long CategorySnapshotRevision,
    Guid Owner,
    long Fence,
    DateTimeOffset ExpiresAtUtc,
    int AttemptCount,
    int? DiscoveredPageCount,
    int TransientFailureCount = 0);
