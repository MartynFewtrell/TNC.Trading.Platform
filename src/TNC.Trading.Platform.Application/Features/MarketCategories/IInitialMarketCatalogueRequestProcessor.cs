namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal interface IInitialMarketCatalogueRequestProcessor
{
    Task ProcessNextAsync(CancellationToken cancellationToken);
}
