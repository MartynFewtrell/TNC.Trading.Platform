namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed class MarketCategoryInstrumentEnvironmentChangedException() :
    InvalidOperationException("The applied IG environment does not match the requested environment.")
{
}
