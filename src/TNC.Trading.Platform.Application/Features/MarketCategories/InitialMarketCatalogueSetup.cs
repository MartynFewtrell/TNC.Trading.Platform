using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed class InitialMarketCatalogueSetup(
    IMarketCategoryInstrumentFrequencyReader frequencyReader, IProtectedCredentialService credentialService)
{
    public async Task<MarketCategoryInstrumentFrequency?> ReadConfiguredFrequencyAsync(
        Guid environmentId, BrokerEnvironmentKind kind, CancellationToken cancellationToken)
    {
        try
        {
            var frequency = await frequencyReader.ReadAsync(kind, cancellationToken).ConfigureAwait(false);
            if (frequency.ApprovedNonTradingDailyRequestAllowance is null or <= 0)
            {
                return null;
            }

            var presence = await credentialService.GetPresenceAsync(environmentId, cancellationToken).ConfigureAwait(false);
            return presence.IsAuthenticationReady ? frequency : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
