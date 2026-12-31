namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed record MarketCategoryInstrumentCollectionCommandResult(
    MarketCategoryInstrumentCollectionCommandStatus Status,
    MarketCategoryInstrumentSavedStatus? Saved = null,
    Guid? AppliedEnvironmentId = null);
