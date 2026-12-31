namespace TNC.Trading.Platform.Api.Features.Platform;

internal sealed record MarketCategorySavedRequestResponse(
    string State, string? SafeReason, DateTimeOffset? NextEligibleAtUtc, bool RetryEligible, long? RetryRequestId);
