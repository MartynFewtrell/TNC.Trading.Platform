namespace TNC.Trading.Platform.Api.Features.Platform;

/// <summary>Browser-safe saved state; no provider diagnostics or lease details.</summary>
internal sealed record InitialMarketCatalogueStatusResponse(
    string State,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? NextWindowOpeningUtc,
    string? FailureDetail,
    bool RetryEligible,
    long RequestId,
    string? SafeReason);
