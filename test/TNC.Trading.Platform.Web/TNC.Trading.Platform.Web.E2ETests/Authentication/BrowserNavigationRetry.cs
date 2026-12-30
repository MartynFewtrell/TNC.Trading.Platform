using Microsoft.Playwright;

namespace TNC.Trading.Platform.Web.E2ETests.Authentication;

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
