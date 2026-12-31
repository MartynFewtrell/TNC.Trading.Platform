namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal enum MarketCategoryInstrumentCollectionCommandStatus
{
    Saved,
    CategoryNotFound,
    RetryIneligible,
    EnvironmentChanged,
    AppliedEnvironmentUnavailable
}
