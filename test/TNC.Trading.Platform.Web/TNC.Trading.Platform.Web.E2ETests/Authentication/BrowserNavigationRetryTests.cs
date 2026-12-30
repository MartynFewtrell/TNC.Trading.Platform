using Microsoft.Playwright;
using TNC.Trading.Platform.TestShared.Authentication;

namespace TNC.Trading.Platform.Web.E2ETests.Authentication;

public sealed class BrowserNavigationRetryTests
{
    /// <summary>
    /// Verifies a network-change navigation failure is retried once and can succeed.
    /// This protects browser startup from a transient network interface change without skipping navigation.
    /// </summary>
    [Fact]
    public async Task OnNetworkChangedAsync_ShouldRetry_WhenNavigationReportsNetworkChanged()
    {
        var attempts = 0;

        await BrowserNavigationRetry.OnNetworkChangedAsync(() =>
            ++attempts == 1
                ? Task.FromException(new PlaywrightException("net::ERR_NETWORK_CHANGED at https://localhost"))
                : Task.CompletedTask);

        Assert.Equal(2, attempts);
    }

    /// <summary>
    /// Verifies other browser failures are surfaced immediately without retrying.
    /// This prevents unrelated navigation defects being mistaken for network changes.
    /// </summary>
    [Fact]
    public async Task OnNetworkChangedAsync_ShouldPropagate_WhenNavigationFailsForAnotherReason()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<PlaywrightException>(() => BrowserNavigationRetry.OnNetworkChangedAsync(() =>
        {
            attempts++;
            return Task.FromException(new PlaywrightException("net::ERR_CONNECTION_REFUSED"));
        }));

        Assert.Equal(1, attempts);
    }

    /// <summary>
    /// Verifies a repeated network change fails after the single retry.
    /// This keeps persistent network problems visible instead of masking them.
    /// </summary>
    [Fact]
    public async Task OnNetworkChangedAsync_ShouldPropagate_WhenNetworkChangePersists()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<PlaywrightException>(() => BrowserNavigationRetry.OnNetworkChangedAsync(() =>
        {
            attempts++;
            return Task.FromException(new PlaywrightException("net::ERR_NETWORK_CHANGED"));
        }));

        Assert.Equal(2, attempts);
    }
}
