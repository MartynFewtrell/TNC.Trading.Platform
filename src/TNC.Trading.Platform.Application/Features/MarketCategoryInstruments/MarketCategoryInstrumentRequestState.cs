namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal enum MarketCategoryInstrumentRequestState
{
    Queued,
    Running,
    WaitingForWindow,
    WaitingForAllowance,
    Failed,
    Succeeded,
    Removed
}
