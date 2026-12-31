namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed record InitialMarketCatalogueAdmissionResult(
    InitialMarketCatalogueAdmissionOutcome Outcome,
    InitialMarketCatalogueStatus? Status = null);
