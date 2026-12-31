namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed record MarketCategoryInstrumentQueuedRequest(
    long RequestId,
    MarketCategoryInstrumentRequestState State,
    DateTimeOffset EligibleAtUtc,
    string? SafeReason);
