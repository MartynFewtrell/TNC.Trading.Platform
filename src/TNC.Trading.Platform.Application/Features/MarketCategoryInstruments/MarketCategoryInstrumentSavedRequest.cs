namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed record MarketCategoryInstrumentSavedRequest(
    MarketCategoryInstrumentRequestState State,
    string? SafeReason,
    DateTimeOffset? NextEligibleAtUtc,
    long? RetryRequestId);
