using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Application.Features.MarketCategories;

// Callers enforce trigger and retry authorization separately. A normal trigger never retries a failed request.
internal sealed class RequestInitialMarketCatalogueHandler(
    IAppliedBrokerEnvironmentContextResolver environmentResolver,
    IInitialMarketCatalogueRequestStore store)
{
    public async Task<InitialMarketCatalogueAdmissionResult> HandleAsync(
        Guid expectedEnvironmentId, long? failedRequestId, CancellationToken cancellationToken)
    {
        var applied = await environmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (!MarketCategoryInstrumentEnvironment.TryGetSupported(applied, out var kind)
            || applied.BrokerEnvironmentId != expectedEnvironmentId)
        {
            return new(InitialMarketCatalogueAdmissionOutcome.EnvironmentUnavailable);
        }

        try
        {
            return await store.AdmitAsync(applied, kind, failedRequestId, cancellationToken).ConfigureAwait(false);
        }
        catch (MarketCategoryInstrumentEnvironmentChangedException)
        {
            return new(InitialMarketCatalogueAdmissionOutcome.EnvironmentUnavailable);
        }
    }
}
