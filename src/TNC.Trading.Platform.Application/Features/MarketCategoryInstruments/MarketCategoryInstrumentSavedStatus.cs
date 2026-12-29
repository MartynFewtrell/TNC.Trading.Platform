namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed record MarketCategoryInstrumentSavedStatus(
    string CategoryCode,
    bool Interested,
    long? SnapshotVersion,
    DateTimeOffset? LastRetrievedAtUtc,
    MarketCategoryInstrumentSavedRequest? Request);
