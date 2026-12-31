using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal interface IInitialMarketCatalogueRequestStore
{
    Task<InitialMarketCatalogueStatus?> GetStatusAsync(Guid environmentId, CancellationToken cancellationToken);

    Task<InitialMarketCatalogueAdmissionResult> AdmitAsync(
        AppliedBrokerEnvironmentContext applied,
        BrokerEnvironmentKind kind,
        long? failedRequestId,
        CancellationToken cancellationToken);

    Task<InitialMarketCatalogueClaim?> ClaimAsync(
        AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind, CancellationToken cancellationToken);

    Task<bool> MarkRunningAsync(InitialMarketCatalogueClaim claim, CancellationToken cancellationToken);

    Task FinishAsync(
        InitialMarketCatalogueClaim claim,
        InitialMarketCatalogueState state,
        DateTimeOffset? nextWindowOpeningUtc,
        MarketCategoriesFailureCategory? failure,
        CancellationToken cancellationToken);
}
