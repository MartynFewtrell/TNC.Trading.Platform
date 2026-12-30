using Microsoft.Playwright;

namespace TNC.Trading.Platform.TestShared.Authentication;

internal static class BrowserNavigationRetry
{
    internal static async Task OnNetworkChangedAsync(Func<Task> navigate)
    {
        try
        {
            await navigate();
        }
        catch (PlaywrightException exception) when (exception.Message.StartsWith("net::ERR_NETWORK_CHANGED", StringComparison.Ordinal))
        {
            await navigate();
        }
    }
}
