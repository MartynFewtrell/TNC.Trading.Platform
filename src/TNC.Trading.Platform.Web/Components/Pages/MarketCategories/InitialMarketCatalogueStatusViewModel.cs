namespace TNC.Trading.Platform.Web.Components.Pages;

internal sealed record InitialMarketCatalogueStatusViewModel(
    string State,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? NextWindowOpeningUtc,
    string? FailureDetail,
    bool RetryEligible,
    long RequestId,
    string? SafeReason);
