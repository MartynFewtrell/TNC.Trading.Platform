using Microsoft.EntityFrameworkCore;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

internal sealed class EfMarketCategoryInstrumentStatusReader(
    PlatformDbContext dbContext,
    IAppliedBrokerEnvironmentContextResolver? contextResolver = null) : IMarketCategoryInstrumentStatusReader
{
    public async Task<MarketCategoryInstrumentCollectionStatus> ReadAsync(
        BrokerEnvironmentKind appliedBrokerEnvironment,
        DateOnly tradingDay,
        CancellationToken cancellationToken)
    {
        var environmentId = await EfMarketCategoryInstrumentEnvironmentResolver.ResolveAppliedIdAsync(
            dbContext,
            contextResolver,
            appliedBrokerEnvironment,
            cancellationToken,
            requireExecutable: false).ConfigureAwait(false);
        return await ReadCoreAsync(environmentId, appliedBrokerEnvironment, tradingDay, includeNeverCollected: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<MarketCategoryInstrumentCollectionStatus> ReadAsync(
        Guid environmentId, BrokerEnvironmentKind appliedBrokerEnvironment, DateOnly tradingDay, CancellationToken cancellationToken) =>
        ReadCoreAsync(environmentId, appliedBrokerEnvironment, tradingDay, includeNeverCollected: true, cancellationToken);

    private async Task<MarketCategoryInstrumentCollectionStatus> ReadCoreAsync(
        Guid environmentId, BrokerEnvironmentKind appliedBrokerEnvironment, DateOnly tradingDay, bool includeNeverCollected,
        CancellationToken cancellationToken)
    {
        // Accounting can create a Pending row before any scheduled lease has been acquired.
        // A genuine Pending attempt retains its fence after releasing the lease.
        var cycle = await dbContext.InstrumentCollectionCycleStates.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay)
            .Where(item => item.Outcome != "Pending" || item.LeaseFence > 0)
            .OrderByDescending(item => item.ScheduledSlot)
            .Select(item => new
            {
                item.ScheduledSlot,
                item.Outcome,
                item.CategoryPrerequisite,
                item.CategoryPrerequisiteSafeError,
                item.UsedRequestBudget
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var allowance = await dbContext.InstrumentCollectionSettings.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .Select(item => item.ApprovedNonTradingDailyRequestAllowance)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var usedBudget = await dbContext.InstrumentCollectionCycleStates.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay)
            .SumAsync(item => (int?)item.UsedRequestBudget, cancellationToken).ConfigureAwait(false) ?? 0;
        var categoryRefresh = await dbContext.MarketCategoryCatalogStates.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .Select(item => (DateTimeOffset?)item.LastRefreshedAtUtc)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var currentCategories = await (
            from category in dbContext.MarketCategories.AsNoTracking()
            where category.BrokerEnvironmentId == environmentId
            join snapshot in dbContext.MarketCategoryInstrumentCatalogStates.AsNoTracking()
                on new { category.BrokerEnvironmentId, CategoryCode = category.Code }
                equals new { snapshot.BrokerEnvironmentId, snapshot.CategoryCode } into snapshots
            from snapshot in snapshots.DefaultIfEmpty()
            where includeNeverCollected || snapshot != null
            select new { CategoryCode = category.Code, LastRefreshedAtUtc = (DateTimeOffset?)snapshot.LastRefreshedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var attempts = await dbContext.InstrumentCollectionCategoryAttempts.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var latestAttempts = attempts.ToLookup(item => item.CategoryCode, StringComparer.Ordinal);
        var categories = currentCategories
            .OrderBy(item => item.CategoryCode, StringComparer.Ordinal)
            .Select(snapshot =>
            {
                var latestAttempt = latestAttempts[snapshot.CategoryCode]
                    .OrderByDescending(item => item.ScheduledSlot)
                    .FirstOrDefault();
                if (includeNeverCollected && latestAttempt?.SafeError is not null && snapshot.LastRefreshedAtUtc > latestAttempt.UpdatedAtUtc)
                {
                    latestAttempt = null;
                }
                return new MarketCategoryInstrumentCategoryStatus(
                    snapshot.CategoryCode,
                    snapshot.LastRefreshedAtUtc,
                    latestAttempt?.Attempts ?? 0,
                    latestAttempt?.State,
                    latestAttempt?.SafeError);
            })
            .ToArray();
        return new(
            appliedBrokerEnvironment,
            tradingDay,
            categoryRefresh,
            cycle?.ScheduledSlot,
            cycle?.Outcome,
            cycle?.CategoryPrerequisite,
            cycle?.CategoryPrerequisiteSafeError,
            usedBudget,
            allowance,
            categories);
    }
}
