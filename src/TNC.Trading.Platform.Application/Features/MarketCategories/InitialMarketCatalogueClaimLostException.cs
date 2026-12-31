namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed class InitialMarketCatalogueClaimLostException()
    : InvalidOperationException("The initial catalogue claim expired or another refresh saved the catalogue.");
