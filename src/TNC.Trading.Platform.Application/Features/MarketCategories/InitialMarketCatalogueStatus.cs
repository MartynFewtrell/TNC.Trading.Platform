namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed record InitialMarketCatalogueStatus(
    InitialMarketCatalogueState State,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? NextWindowOpeningUtc,
    MarketCategoriesFailureCategory? Failure,
    long RequestId)
{
    // Setup, schedule and local allowance blocks are not explicit retry candidates.
    public bool RetryEligible => State == InitialMarketCatalogueState.Failed && Failure is
        (MarketCategoriesFailureCategory.RateLimited or MarketCategoriesFailureCategory.MalformedProviderData
        or MarketCategoriesFailureCategory.Timeout or MarketCategoriesFailureCategory.Unauthorized
        or MarketCategoriesFailureCategory.Unavailable or MarketCategoriesFailureCategory.Rejected
        or MarketCategoriesFailureCategory.Transient);
}
