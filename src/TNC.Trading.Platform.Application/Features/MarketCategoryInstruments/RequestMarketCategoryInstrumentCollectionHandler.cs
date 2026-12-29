using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed class RequestMarketCategoryInstrumentCollectionHandler(
    IAppliedBrokerEnvironmentContextResolver appliedEnvironmentResolver,
    IMarketCategoryInstrumentCollectionRequestStore requestStore)
{
    public async Task<MarketCategoryInstrumentCollectionCommandResult> HandleAsync(
        string categoryCode, Guid expectedEnvironmentId, long? failedRequestId, string requestedBy,
        CancellationToken cancellationToken)
    {
        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (applied is not null && applied.BrokerEnvironmentId != expectedEnvironmentId)
        {
            return new(MarketCategoryInstrumentCollectionCommandStatus.EnvironmentChanged);
        }

        if (!MarketCategoryInstrumentEnvironment.TryGetSupported(applied, out var environment))
        {
            return new(MarketCategoryInstrumentCollectionCommandStatus.AppliedEnvironmentUnavailable);
        }

        try
        {
            return await requestStore.RequestCollectionAsync(expectedEnvironmentId, environment, categoryCode, failedRequestId,
                requestedBy, cancellationToken).ConfigureAwait(false);
        }
        catch (MarketCategoryInstrumentEnvironmentChangedException)
        {
            return new(MarketCategoryInstrumentCollectionCommandStatus.EnvironmentChanged);
        }
    }
}
