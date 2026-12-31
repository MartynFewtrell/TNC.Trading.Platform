namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal enum InitialMarketCatalogueAdmissionOutcome
{
    Accepted,
    SnapshotAlreadySaved,
    SetupRequired,
    EnvironmentUnavailable,
    RetryNotAvailable
}
