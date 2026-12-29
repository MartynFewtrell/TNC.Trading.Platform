using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Atomically writes environment-scoped Interest and queues newly selected categories without collecting instruments.</summary>
internal interface IMarketCategoryInstrumentInterestWriter
{
    Task<long> SaveAsync(
        BrokerEnvironmentKind appliedBrokerEnvironment,
        IReadOnlyList<MarketCategoryInstrumentInterest> interests,
        long expectedRevision,
        CancellationToken cancellationToken,
        Guid? expectedEnvironmentId = null,
        string? requestedBy = null);
}
