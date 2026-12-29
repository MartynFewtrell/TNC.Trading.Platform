namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal interface IMarketCategoryInstrumentRequestProcessor
{
    Task<DateTimeOffset> ProcessNextAsync(CancellationToken cancellationToken);
}
