namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal enum InitialMarketCatalogueState
{
    Queued,
    WaitingForWindow,
    WaitingForAllowance,
    WaitingForSetup,
    Running,
    Completed,
    Failed
}
