using System.Data;
using Microsoft.EntityFrameworkCore;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

internal sealed class EfMarketCategoryInstrumentCollectionRequestStore(
    PlatformDbContext dbContext,
    IAppliedBrokerEnvironmentContextResolver? contextResolver = null,
    TimeProvider? timeProvider = null) : IMarketCategoryInstrumentCollectionRequestStore
{
    private DateTimeOffset Now => (timeProvider ?? TimeProvider.System).GetUtcNow();

    public async Task<MarketCategoryInstrumentQueuedRequest?> EnqueuePreviewAsync(Guid environmentId, BrokerEnvironmentKind environment,
        string categoryCode, string requestedBy, CancellationToken cancellationToken) =>
        (await EnqueueAsync(environmentId, environment, categoryCode, requestedBy, null, cancellationToken).ConfigureAwait(false)).Request;

    public async Task<MarketCategoryInstrumentQueuedRequest?> RetryAsync(Guid environmentId, BrokerEnvironmentKind environment,
        string categoryCode, long failedRequestId, string requestedBy, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(failedRequestId);
        return (await EnqueueAsync(environmentId, environment, categoryCode, requestedBy, failedRequestId, cancellationToken)
            .ConfigureAwait(false)).Request;
    }

    public async Task<MarketCategoryInstrumentCollectionCommandResult> RequestCollectionAsync(
        Guid environmentId, BrokerEnvironmentKind environment, string categoryCode, long? failedRequestId,
        string requestedBy, CancellationToken cancellationToken) =>
        (await EnqueueAsync(environmentId, environment, categoryCode, requestedBy, failedRequestId, cancellationToken)
            .ConfigureAwait(false)).Result;

    public async Task<IReadOnlyList<MarketCategoryInstrumentSavedStatus>> ReadSavedAsync(
        Guid environmentId, string? categoryCode, CancellationToken cancellationToken)
    {
        var rows = await SavedRows(environmentId, categoryCode).ToListAsync(cancellationToken).ConfigureAwait(false);
        var capacity = rows.Any(row => row.Request?.SafeReason == nameof(MarketCategoryInstrumentFailureCategory.AllowanceTooSmall))
            ? await ReadCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false)
            : null;
        var now = Now;
        return rows.Where(row => categoryCode is null || string.Equals(row.Code, categoryCode, StringComparison.Ordinal))
            .Select(row => ToSavedStatus(row, row.Request, capacity, now)).ToArray();
    }

    private IQueryable<SavedRow> SavedRows(Guid environmentId, string? categoryCode) =>
        from category in dbContext.MarketCategories.AsNoTracking()
        where category.BrokerEnvironmentId == environmentId && (categoryCode == null || category.Code == categoryCode)
        join snapshot in dbContext.MarketCategoryInstrumentCatalogStates.AsNoTracking()
            on new { category.BrokerEnvironmentId, CategoryCode = category.Code }
            equals new { snapshot.BrokerEnvironmentId, snapshot.CategoryCode } into snapshots
        from snapshot in snapshots.DefaultIfEmpty()
        select new SavedRow(category.Code,
            dbContext.MarketCategoryInterests.Any(interest => interest.BrokerEnvironmentId == environmentId
                && interest.CategoryCode == category.Code),
            (long?)snapshot.SnapshotVersion,
            (DateTimeOffset?)snapshot.LastRefreshedAtUtc,
            dbContext.MarketCategoryInstrumentCollectionRequests.AsNoTracking()
                .Where(request => request.BrokerEnvironmentId == environmentId && request.CategoryCode == category.Code
                    && request.CatalogueRemovedAtUtc == null)
                .OrderByDescending(request => request.RequestId).FirstOrDefault());

    private Task<int?> ReadCapacityAsync(Guid environmentId, CancellationToken cancellationToken) =>
        dbContext.InstrumentCollectionSettings.AsNoTracking().Where(item => item.BrokerEnvironmentId == environmentId)
            .Select(item => item.ApprovedNonTradingDailyRequestAllowance).SingleOrDefaultAsync(cancellationToken);

    private static bool IsCurrentFailure(SavedRow row, MarketCategoryInstrumentCollectionRequestEntity request) =>
        request.State == MarketCategoryInstrumentRequestState.Failed
        && !(row.RetrievedAtUtc > request.EligibleAtUtc);

    private static bool CanRetry(SavedRow row, MarketCategoryInstrumentCollectionRequestEntity request, int? capacity, DateTimeOffset now) =>
        IsCurrentFailure(row, request) && request.EligibleAtUtc <= now
        && (request.SafeReason != nameof(MarketCategoryInstrumentFailureCategory.AllowanceTooSmall)
            || capacity >= Math.Max(2L, 1L + (request.DiscoveredPageCount ?? 0)));

    private static MarketCategoryInstrumentSavedStatus ToSavedStatus(
        SavedRow row, MarketCategoryInstrumentCollectionRequestEntity? request, int? capacity, DateTimeOffset now)
    {
        MarketCategoryInstrumentSavedRequest? status = null;
        if (request is not null && request.State != MarketCategoryInstrumentRequestState.Removed
            && (request.State != MarketCategoryInstrumentRequestState.Failed || IsCurrentFailure(row, request)))
        {
            status = new(request.State, request.SafeReason,
                request.State is MarketCategoryInstrumentRequestState.WaitingForWindow
                    or MarketCategoryInstrumentRequestState.WaitingForAllowance
                    || request.State == MarketCategoryInstrumentRequestState.Queued && request.EligibleAtUtc > now
                    ? request.EligibleAtUtc : null,
                CanRetry(row, request, capacity, now) ? request.RequestId : null);
        }

        return new(row.Code, row.Interested, row.SnapshotVersion, row.RetrievedAtUtc, status);
    }

    private sealed record SavedRow(string Code, bool Interested, long? SnapshotVersion, DateTimeOffset? RetrievedAtUtc,
        MarketCategoryInstrumentCollectionRequestEntity? Request);

    private Task<(MarketCategoryInstrumentCollectionCommandResult Result, MarketCategoryInstrumentQueuedRequest? Request)> EnqueueAsync(
        Guid environmentId, BrokerEnvironmentKind environment,
        string categoryCode, string requestedBy, long? failedRequestId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);
        if (categoryCode.Length > 128 || requestedBy.Length > 256)
        {
            throw new ArgumentException("The category code or requesting actor exceeds the supported length.");
        }

        return WithQueueLockAsync<(MarketCategoryInstrumentCollectionCommandResult Result, MarketCategoryInstrumentQueuedRequest? Request)>(
            environmentId, environment, async () =>
        {
            // Match category codes ordinally, including on databases with a case-insensitive default collation.
            var rows = await SavedRows(environmentId, categoryCode).ToListAsync(cancellationToken).ConfigureAwait(false);
            var row = rows.SingleOrDefault(item => string.Equals(item.Code, categoryCode, StringComparison.Ordinal));
            if (row is null)
            {
                return (new(MarketCategoryInstrumentCollectionCommandStatus.CategoryNotFound), null);
            }

            var latest = row.Request;
            var now = Now;
            var capacity = latest?.SafeReason == nameof(MarketCategoryInstrumentFailureCategory.AllowanceTooSmall)
                ? await ReadCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false)
                : null;
            (MarketCategoryInstrumentCollectionCommandResult, MarketCategoryInstrumentQueuedRequest?) Saved(
                MarketCategoryInstrumentCollectionRequestEntity? request) =>
                (new(MarketCategoryInstrumentCollectionCommandStatus.Saved, ToSavedStatus(row, request, capacity, now), environmentId),
                    request is null ? null : ToQueuedRequest(request));

            if (failedRequestId is null)
            {
                // A catalogue state row also represents a successful complete-empty snapshot.
                if (latest is not null || row.SnapshotVersion.HasValue)
                {
                    return Saved(latest);
                }
            }
            else if (latest is null || latest.RequestId != failedRequestId || !CanRetry(row, latest, capacity, now))
            {
                // Retry always appends immediately after the targeted failure under this same lock.
                // A repeated command is valid only if that failure actually got such a successor.
                if (latest is not null && latest.RequestId > failedRequestId)
                {
                    var targetAndSuccessor = await dbContext.MarketCategoryInstrumentCollectionRequests.AsNoTracking()
                        .Where(item => item.BrokerEnvironmentId == environmentId && item.CategoryCode == categoryCode
                            && item.CatalogueRemovedAtUtc == null && item.RequestId >= failedRequestId)
                        .OrderBy(item => item.RequestId).Take(2)
                        .Select(item => new { item.RequestId, item.State, item.Source })
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    if (targetAndSuccessor.Count == 2 && targetAndSuccessor[0].RequestId == failedRequestId
                        && targetAndSuccessor[0].State == MarketCategoryInstrumentRequestState.Failed
                        && targetAndSuccessor[1].Source == MarketCategoryInstrumentRequestSource.Retry)
                    {
                        return Saved(latest);
                    }
                }

                return (new(MarketCategoryInstrumentCollectionCommandStatus.RetryIneligible),
                    latest is null ? null : ToQueuedRequest(latest));
            }

            var request = NewRequest(environmentId, categoryCode, failedRequestId is null
                ? MarketCategoryInstrumentRequestSource.Preview : MarketCategoryInstrumentRequestSource.Retry, now, requestedBy);
            if (failedRequestId is not null)
            {
                request.DiscoveredPageCount = latest?.DiscoveredPageCount;
            }

            dbContext.MarketCategoryInstrumentCollectionRequests.Add(request);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Saved(request);
        }, cancellationToken, reportEnvironmentChange: true);
    }

    public Task<int> ReconcileAsync(Guid environmentId, BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
        WithQueueLockAsync(environmentId, environment, async () =>
        {
            var codes = await dbContext.MarketCategories.Where(category => category.BrokerEnvironmentId == environmentId
                && dbContext.MarketCategoryInterests.Any(interest => interest.BrokerEnvironmentId == environmentId && interest.CategoryCode == category.Code)
                && !dbContext.MarketCategoryInstrumentCatalogStates.Any(snapshot => snapshot.BrokerEnvironmentId == environmentId && snapshot.CategoryCode == category.Code)
                && !dbContext.MarketCategoryInstrumentCollectionRequests.Any(request => request.BrokerEnvironmentId == environmentId
                    && request.CategoryCode == category.Code && request.CatalogueRemovedAtUtc == null))
                .Select(category => category.Code).ToListAsync(cancellationToken).ConfigureAwait(false);
            var now = Now;
            dbContext.MarketCategoryInstrumentCollectionRequests.AddRange(codes.Select(code =>
                NewRequest(environmentId, code, MarketCategoryInstrumentRequestSource.Reconciliation, now)));
            if (codes.Count > 0)
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            return codes.Count;
        }, cancellationToken);

    public Task<MarketCategoryInstrumentRequestClaim?> ClaimAsync(Guid environmentId, BrokerEnvironmentKind environment,
        Guid owner, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        if (owner == Guid.Empty)
        {
            throw new ArgumentException("A request lease requires a nonempty owner.", nameof(owner));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        return WithQueueLockAsync<MarketCategoryInstrumentRequestClaim?>(environmentId, environment, async () =>
        {
            var revision = await dbContext.MarketCategoryCatalogStates
                .Where(item => item.BrokerEnvironmentId == environmentId)
                .Select(item => (long?)item.Revision).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (revision is null)
            {
                return null;
            }

            var now = Now;
            var eligible = ActiveRequests(dbContext, environmentId)
                .Where(item => item.EligibleAtUtc <= now
                    && (item.State != MarketCategoryInstrumentRequestState.Running || item.LeaseExpiresAtUtc <= now)
                    && dbContext.MarketCategories.Any(category => category.BrokerEnvironmentId == environmentId && category.Code == item.CategoryCode));
            var liveScheduled = EfMarketCategoryInstrumentCycleStore.LiveScheduledCategories(dbContext, environmentId, now);
            eligible = eligible.Where(item => !liveScheduled.Contains(item.CategoryCode));
            var candidate = await eligible.AsNoTracking().OrderBy(item => item.EligibleAtUtc).ThenBy(item => item.RequestId)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (candidate is null)
            {
                return null;
            }

            var expiry = Now.Add(leaseDuration);
            var fence = checked(candidate.LeaseFence + 1);
            var attempts = checked(candidate.AttemptCount + 1);
            var updated = await eligible.Where(item => item.RequestId == candidate.RequestId && item.LeaseFence == candidate.LeaseFence)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.State, MarketCategoryInstrumentRequestState.Running)
                    .SetProperty(item => item.LeaseOwner, owner)
                    .SetProperty(item => item.LeaseFence, fence)
                    .SetProperty(item => item.LeaseExpiresAtUtc, expiry)
                    .SetProperty(item => item.AttemptCount, attempts)
                    .SetProperty(item => item.SafeReason, (string?)null), cancellationToken).ConfigureAwait(false);
            return updated == 1
                ? new(environmentId, environment, candidate.RequestId, candidate.CategoryCode, revision.Value,
                    owner, fence, expiry, attempts, candidate.DiscoveredPageCount, candidate.TransientFailureCount)
                : null;
        }, cancellationToken);
    }

    public Task<MarketCategoryInstrumentRequestClaim?> RenewAsync(MarketCategoryInstrumentRequestClaim claim,
        TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        return WithQueueLockAsync<MarketCategoryInstrumentRequestClaim?>(claim.BrokerEnvironmentId, claim.Environment, async () =>
        {
            var current = CurrentCatalogueClaim(dbContext, claim, Now);
            var existingExpiry = await current.Select(item => item.LeaseExpiresAtUtc)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (existingExpiry is not { } validUntil)
            {
                return null;
            }

            var now = Now;
            if (validUntil <= now)
            {
                return null;
            }

            var expiry = now.Add(leaseDuration);
            if (validUntil >= expiry)
            {
                return claim with { ExpiresAtUtc = validUntil };
            }

            var count = await CurrentCatalogueClaim(dbContext, claim, now).ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.LeaseExpiresAtUtc, expiry), cancellationToken).ConfigureAwait(false);
            return count == 1 ? claim with { ExpiresAtUtc = expiry } : null;
        }, cancellationToken);
    }

    public Task<bool> RecordPageCountAsync(MarketCategoryInstrumentRequestClaim claim, int pageCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);
        return WithQueueLockAsync(claim.BrokerEnvironmentId, claim.Environment, async () =>
            await CurrentCatalogueClaim(dbContext, claim, Now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DiscoveredPageCount, pageCount), cancellationToken)
                .ConfigureAwait(false) == 1, cancellationToken);
    }

    public Task<bool> ReleaseAsync(MarketCategoryInstrumentRequestClaim claim, MarketCategoryInstrumentRequestState state,
        DateTimeOffset eligibleAtUtc, string? safeReason, CancellationToken cancellationToken, bool recordTransientFailure = false)
    {
        if (state is not (MarketCategoryInstrumentRequestState.Queued or MarketCategoryInstrumentRequestState.WaitingForWindow
            or MarketCategoryInstrumentRequestState.WaitingForAllowance or MarketCategoryInstrumentRequestState.Failed))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (safeReason is not null && (safeReason.Length is 0 or > 128
            || safeReason.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')))
        {
            throw new ArgumentException("Supply a safe reason code, not provider or exception text.", nameof(safeReason));
        }

        return WithQueueLockAsync(claim.BrokerEnvironmentId, claim.Environment, async () =>
        {
            var interrupted = !await dbContext.MarketCategoryCatalogStates.AnyAsync(item =>
                item.BrokerEnvironmentId == claim.BrokerEnvironmentId && item.Revision == claim.CategorySnapshotRevision,
                cancellationToken).ConfigureAwait(false);
            var now = Now;
            var effectiveState = interrupted ? MarketCategoryInstrumentRequestState.Queued : state;
            var eligible = interrupted ? now : eligibleAtUtc.ToUniversalTime();
            var reason = interrupted ? "CatalogueChanged" : safeReason;
            var failureIncrement = interrupted || !recordTransientFailure ? 0 : 1;
            return await CurrentClaim(dbContext, claim, now).ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.State, effectiveState)
                .SetProperty(item => item.EligibleAtUtc, eligible)
                .SetProperty(item => item.SafeReason, reason)
                .SetProperty(item => item.TransientFailureCount, item => item.TransientFailureCount + failureIncrement)
                .SetProperty(item => item.LeaseOwner, (Guid?)null)
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTimeOffset?)null), cancellationToken)
                .ConfigureAwait(false) == 1;
        }, cancellationToken);
    }

    // The publication transaction must hold the catalogue/queue lock, check applied context,
    // write the complete run and saved snapshot first, and roll back if this update loses the fence.
    internal static Task<int> CompleteWithinPublicationAsync(PlatformDbContext context, MarketCategoryInstrumentRequestClaim claim,
        Guid collectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Request completion must participate in snapshot publication.");
        }

        return CurrentClaim(context, claim, now)
            .Where(item => context.MarketCategoryCatalogStates.Any(catalogue => catalogue.BrokerEnvironmentId == claim.BrokerEnvironmentId
                    && catalogue.Revision == claim.CategorySnapshotRevision)
                && context.MarketCategoryInstrumentCollectionRuns.Any(run => run.CollectionId == collectionId && run.IsComplete
                    && run.BrokerEnvironmentId == claim.BrokerEnvironmentId && run.CategoryCode == item.CategoryCode
                    && run.CategorySnapshotRevision == claim.CategorySnapshotRevision
                    && run.CollectionRequestId == claim.RequestId)
                && context.MarketCategoryInstrumentCatalogStates.Any(snapshot => snapshot.BrokerEnvironmentId == claim.BrokerEnvironmentId
                    && snapshot.CategoryCode == item.CategoryCode && snapshot.CollectionId == collectionId))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.State, MarketCategoryInstrumentRequestState.Succeeded)
                .SetProperty(item => item.ResultCollectionId, collectionId)
                .SetProperty(item => item.SafeReason, (string?)null)
                .SetProperty(item => item.LeaseOwner, (Guid?)null)
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTimeOffset?)null), cancellationToken);
    }

    internal static IQueryable<MarketCategoryInstrumentCollectionRequestEntity> ActiveRequests(PlatformDbContext context, Guid environmentId) =>
        context.MarketCategoryInstrumentCollectionRequests.Where(item => item.BrokerEnvironmentId == environmentId
            && (item.State == MarketCategoryInstrumentRequestState.Queued || item.State == MarketCategoryInstrumentRequestState.Running
                || item.State == MarketCategoryInstrumentRequestState.WaitingForWindow || item.State == MarketCategoryInstrumentRequestState.WaitingForAllowance));

    internal static async Task RetireCategoriesAsync(PlatformDbContext context, Guid environmentId, string[] codes,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var requests = context.MarketCategoryInstrumentCollectionRequests.Where(item => item.BrokerEnvironmentId == environmentId
            && codes.Contains(item.CategoryCode) && item.CatalogueRemovedAtUtc == null);
        if (context.Database.IsRelational())
        {
            // Preserve terminal history but prevent it from suppressing requests in a future catalogue membership.
            await requests.ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.State, item => item.State == MarketCategoryInstrumentRequestState.Failed
                    || item.State == MarketCategoryInstrumentRequestState.Succeeded ? item.State : MarketCategoryInstrumentRequestState.Removed)
                .SetProperty(item => item.CatalogueRemovedAtUtc, now)
                .SetProperty(item => item.LeaseOwner, (Guid?)null)
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
            return;
        }

        foreach (var request in await requests.ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            if (request.State is not (MarketCategoryInstrumentRequestState.Failed or MarketCategoryInstrumentRequestState.Succeeded))
            {
                request.State = MarketCategoryInstrumentRequestState.Removed;
            }

            request.CatalogueRemovedAtUtc = now;
            request.LeaseOwner = null;
            request.LeaseExpiresAtUtc = null;
        }
    }

    internal static MarketCategoryInstrumentCollectionRequestEntity NewRequest(Guid environmentId, string categoryCode,
        MarketCategoryInstrumentRequestSource source, DateTimeOffset now, string? requestedBy = null) => new()
        {
            BrokerEnvironmentId = environmentId,
            CategoryCode = categoryCode,
            Source = source,
            RequestedAtUtc = now,
            RequestedBy = requestedBy,
            EligibleAtUtc = now,
            State = MarketCategoryInstrumentRequestState.Queued
        };

    internal static IQueryable<MarketCategoryInstrumentCollectionRequestEntity> CurrentCatalogueClaim(PlatformDbContext context,
        MarketCategoryInstrumentRequestClaim claim, DateTimeOffset now) =>
        CurrentClaim(context, claim, now).Where(item => context.MarketCategoryCatalogStates.Any(catalogue =>
            catalogue.BrokerEnvironmentId == item.BrokerEnvironmentId && catalogue.Revision == claim.CategorySnapshotRevision));

    private static IQueryable<MarketCategoryInstrumentCollectionRequestEntity> CurrentClaim(PlatformDbContext context,
        MarketCategoryInstrumentRequestClaim claim, DateTimeOffset now) =>
        context.MarketCategoryInstrumentCollectionRequests.Where(item =>
            item.BrokerEnvironmentId == claim.BrokerEnvironmentId && item.RequestId == claim.RequestId
            && item.CategoryCode == claim.CategoryCode && item.State == MarketCategoryInstrumentRequestState.Running
            && item.LeaseOwner == claim.Owner && item.LeaseFence == claim.Fence && item.LeaseExpiresAtUtc > now
            && context.MarketCategories.Any(category => category.BrokerEnvironmentId == claim.BrokerEnvironmentId
                && category.Code == item.CategoryCode));

    private async Task<T> WithQueueLockAsync<T>(Guid environmentId, BrokerEnvironmentKind environment,
        Func<Task<T>> operation, CancellationToken cancellationToken, bool reportEnvironmentChange = false)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await MarketCategoryInstrumentSqlLock.AcquireAsync(dbContext, $"MarketCategoryInstruments/{environmentId:N}",
            "Exclusive", cancellationToken).ConfigureAwait(false);
        await EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, contextResolver, environmentId, environment, null, cancellationToken,
            reportEnvironmentChange: reportEnvironmentChange).ConfigureAwait(false);
        var result = await operation().ConfigureAwait(false);
        await EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, contextResolver, environmentId, environment, null, cancellationToken,
            reportEnvironmentChange: reportEnvironmentChange).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    private static MarketCategoryInstrumentQueuedRequest ToQueuedRequest(MarketCategoryInstrumentCollectionRequestEntity request) =>
        new(request.RequestId, request.State, request.EligibleAtUtc, request.SafeReason);
}
