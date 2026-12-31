using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Api.Hosting;

internal sealed class MarketCategoryInstrumentCollector(
    IServiceScopeFactory serviceScopeFactory,
    TimeProvider timeProvider,
    ILogger<MarketCategoryInstrumentCollector> logger) : BackgroundService
{
    private static readonly TimeSpan ConfigurationRecheckInterval = TimeSpan.FromSeconds(30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunScheduledAsync(stoppingToken), RunQueuedAsync(stoppingToken), RunInitialCatalogueAsync(stoppingToken));

    private async Task RunInitialCatalogueAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = serviceScopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IInitialMarketCatalogueRequestProcessor>();
                await processor.ProcessNextAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Initial market catalogue collection tick failed.");
            }

            if (!await WaitForNextTickAsync(timeProvider.GetUtcNow().Add(ConfigurationRecheckInterval), stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    // Independent scoped ticks keep a slow queue attempt from postponing scheduled work and
    // vice versa. The durable per-category admission arbitrates overlap, including across hosts.
    private async Task RunQueuedAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            var nextWake = timeProvider.GetUtcNow().Add(ConfigurationRecheckInterval);
            try
            {
                await using var scope = serviceScopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IMarketCategoryInstrumentRequestProcessor>();
                nextWake = await processor.ProcessNextAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Queued market-category instrument collection tick failed.");
            }
            if (!await WaitForNextTickAsync(nextWake, stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task RunScheduledAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = timeProvider.GetTimestamp();
            var result = new MarketCategoryInstrumentCycleResult(
                "PausedAfterUnexpectedFailure",
                timeProvider.GetUtcNow().Add(ConfigurationRecheckInterval),
                0,
                0);
            try
            {
                await using var scope = serviceScopeFactory.CreateAsyncScope();
                var coordinator = scope.ServiceProvider.GetRequiredService<IMarketCategoryInstrumentCycleCoordinator>();
                result = await coordinator.ExecuteDueCycleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Scheduled market-category instrument collection tick failed.");
            }

            logger.LogInformation(
                "Instrument collector tick {Status}: {CompletedCategoryCount} categories completed, {FailedCategoryCount} failed, {ProviderPageCount} provider pages, collection IDs {CollectionIds}, elapsed {ElapsedMilliseconds} ms; next schedule check at {NextWakeUpUtc}.",
                result.Status,
                result.CompletedCategories,
                result.FailedCategories,
                result.ProviderPages,
                result.CollectionIds is null ? string.Empty : string.Join(",", result.CollectionIds),
                timeProvider.GetElapsedTime(startedAt).TotalMilliseconds,
                result.NextWakeUpUtc);

            if (!await WaitForNextTickAsync(result.NextWakeUpUtc, stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task<bool> WaitForNextTickAsync(DateTimeOffset nextWake, CancellationToken stoppingToken)
    {
        var requestedDelay = nextWake - timeProvider.GetUtcNow();
        var delay = requestedDelay <= TimeSpan.Zero
            ? TimeSpan.FromMilliseconds(1)
            : requestedDelay < ConfigurationRecheckInterval ? requestedDelay : ConfigurationRecheckInterval;
        try
        {
            await Task.Delay(delay, timeProvider, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
