using System.Data;
using Microsoft.EntityFrameworkCore;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Infrastructure.Credentials.DataProtection;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

internal sealed class EfInitialMarketCatalogueRequestStore(
    PlatformDbContext dbContext,
    IAppliedBrokerEnvironmentContextResolver environmentResolver,
    ProtectedCredentialService credentials,
    TimeProvider clock) : IInitialMarketCatalogueRequestStore
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private DateTimeOffset Now => clock.GetUtcNow().ToUniversalTime();

    public async Task<InitialMarketCatalogueStatus?> GetStatusAsync(Guid environmentId, CancellationToken cancellationToken) =>
        ToStatus(await Latest(environmentId).AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false));

    public async Task<InitialMarketCatalogueAdmissionResult> AdmitAsync(
        AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind, long? failedRequestId,
        CancellationToken cancellationToken)
    {
        var id = applied.BrokerEnvironmentId;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await LockCatalogueAsync(dbContext, id, cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(applied, kind, cancellationToken).ConfigureAwait(false);
        var latest = await Latest(id).AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (await HasSnapshotAsync(dbContext, id, cancellationToken).ConfigureAwait(false))
        {
            return new(InitialMarketCatalogueAdmissionOutcome.SnapshotAlreadySaved, ToStatus(latest));
        }

        // The scoped credential service uses this same context. Read both prerequisites
        // inside the serializable transaction, keyed by the verified applied ID.
        if (!await dbContext.InstrumentCollectionSettings.AnyAsync(item => item.BrokerEnvironmentId == id
                && item.ApprovedNonTradingDailyRequestAllowance > 0, cancellationToken).ConfigureAwait(false)
            || !(await credentials.GetPresenceAsync(id, cancellationToken).ConfigureAwait(false)).IsAuthenticationReady)
        {
            return new(InitialMarketCatalogueAdmissionOutcome.SetupRequired, ToStatus(latest));
        }

        if (latest is not null && failedRequestId is null)
        {
            return new(InitialMarketCatalogueAdmissionOutcome.Accepted, ToStatus(latest));
        }

        if (failedRequestId is not null && (latest?.RequestId != failedRequestId || ToStatus(latest)?.RetryEligible != true))
        {
            return new(InitialMarketCatalogueAdmissionOutcome.RetryNotAvailable, ToStatus(latest));
        }

        var now = Now;
        var row = new InitialMarketCatalogueRequestEntity
        {
            BrokerEnvironmentId = id,
            RequestedAtUtc = now,
            UpdatedAtUtc = now,
            State = InitialMarketCatalogueState.Queued
        };
        dbContext.InitialMarketCatalogueRequests.Add(row);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(InitialMarketCatalogueAdmissionOutcome.Accepted, ToStatus(row));
    }

    public async Task<InitialMarketCatalogueClaim?> ClaimAsync(
        AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind, CancellationToken cancellationToken)
    {
        var id = applied.BrokerEnvironmentId;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await LockCatalogueAsync(dbContext, id, cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(applied, kind, cancellationToken).ConfigureAwait(false);
        var row = await Latest(id).AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null || !IsActive(row.State))
        {
            return null;
        }

        if (await HasSnapshotAsync(dbContext, id, cancellationToken).ConfigureAwait(false))
        {
            await SetStatusAsync(ForRequest(dbContext, id, row.RequestId), InitialMarketCatalogueState.Completed,
                Now, null, null, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var now = Now;
        if (row.LeaseExpiresAtUtc > now)
        {
            return null;
        }

        var claim = new InitialMarketCatalogueClaim(id, row.RequestId, Guid.NewGuid(), now.Add(LeaseDuration));
        // Keep an existing waiting state visible until the checks show that provider work can start.
        // A recovered Running request must compete for provider admission again.
        var recoveredRunning = row.State == InitialMarketCatalogueState.Running;
        var state = recoveredRunning ? InitialMarketCatalogueState.Queued : row.State;
        var updatedAt = recoveredRunning ? now : row.UpdatedAtUtc;
        await ForRequest(dbContext, id, row.RequestId).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.State, state)
            .SetProperty(item => item.UpdatedAtUtc, updatedAt)
            .SetProperty(item => item.LeaseFence, claim.Fence)
            .SetProperty(item => item.LeaseExpiresAtUtc, claim.ExpiresAtUtc), cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return claim;
    }

    public async Task<bool> MarkRunningAsync(InitialMarketCatalogueClaim claim, CancellationToken cancellationToken)
    {
        var id = claim.BrokerEnvironmentId;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await LockCatalogueAsync(dbContext, id, cancellationToken).ConfigureAwait(false);
        var now = Now;
        // Scheduled lease acquisition uses the same lock. A live cycle can still start
        // its catalogue prerequisite even if it has not marked the prerequisite Running.
        if (await HasSnapshotAsync(dbContext, id, cancellationToken).ConfigureAwait(false)
            || await dbContext.InstrumentCollectionCycleStates.AnyAsync(item =>
                item.BrokerEnvironmentId == id && item.Outcome == "Running" && item.CategoryPrerequisite != "Succeeded"
                && item.LeaseOwner != null && item.LeaseExpiresAtUtc > now, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var marked = await CurrentClaim(dbContext, claim, Now).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.State, InitialMarketCatalogueState.Running)
            .SetProperty(item => item.UpdatedAtUtc, now)
            .SetProperty(item => item.NextWindowOpeningUtc, (DateTimeOffset?)null)
            .SetProperty(item => item.Failure, (MarketCategoriesFailureCategory?)null), cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return marked == 1;
    }

    public async Task FinishAsync(
        InitialMarketCatalogueClaim claim, InitialMarketCatalogueState state,
        DateTimeOffset? nextWindowOpeningUtc, MarketCategoriesFailureCategory? failure, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await LockCatalogueAsync(dbContext, claim.BrokerEnvironmentId, cancellationToken).ConfigureAwait(false);
        var hasSnapshot = await HasSnapshotAsync(dbContext, claim.BrokerEnvironmentId, cancellationToken).ConfigureAwait(false);
        var now = Now;
        await SetStatusAsync(CurrentClaim(dbContext, claim, now), hasSnapshot ? InitialMarketCatalogueState.Completed : state,
            now, hasSnapshot ? null : nextWindowOpeningUtc, hasSnapshot ? null : failure, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static IQueryable<InitialMarketCatalogueRequestEntity> CurrentClaim(
        PlatformDbContext db, InitialMarketCatalogueClaim claim, DateTimeOffset now) =>
        ForRequest(db, claim.BrokerEnvironmentId, claim.RequestId)
            .Where(item => item.LeaseFence == claim.Fence && item.LeaseExpiresAtUtc > now);

    internal static IQueryable<InitialMarketCatalogueRequestEntity> RunningClaim(
        PlatformDbContext db, InitialMarketCatalogueClaim claim, DateTimeOffset now) =>
        CurrentClaim(db, claim, now).Where(item => item.State == InitialMarketCatalogueState.Running);

    internal static Task<int> SetStatusAsync(
        IQueryable<InitialMarketCatalogueRequestEntity> query, InitialMarketCatalogueState state,
        DateTimeOffset now, DateTimeOffset? nextWindowOpeningUtc, MarketCategoriesFailureCategory? failure, CancellationToken token) =>
        query.ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.State, state)
            .SetProperty(item => item.UpdatedAtUtc, now)
            .SetProperty(item => item.NextWindowOpeningUtc, nextWindowOpeningUtc)
            .SetProperty(item => item.Failure, failure)
            .SetProperty(item => item.LeaseFence, (Guid?)null)
            .SetProperty(item => item.LeaseExpiresAtUtc, (DateTimeOffset?)null), token);

    internal static Task LockCatalogueAsync(PlatformDbContext db, Guid id, CancellationToken token) =>
        MarketCategoryInstrumentSqlLock.AcquireAsync(db, $"MarketCategoryInstruments/{id:N}", "Exclusive", token);

    internal static Task<bool> HasSnapshotAsync(PlatformDbContext db, Guid id, CancellationToken token) =>
        db.MarketCategoryCatalogStates.AnyAsync(item => item.BrokerEnvironmentId == id, token);

    private Task VerifyAppliedAsync(AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind, CancellationToken token) =>
        EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, environmentResolver, applied.BrokerEnvironmentId, kind, applied.EndpointProfile, token, reportEnvironmentChange: true);

    private IQueryable<InitialMarketCatalogueRequestEntity> Latest(Guid id) =>
        dbContext.InitialMarketCatalogueRequests.Where(item => item.BrokerEnvironmentId == id).OrderByDescending(item => item.RequestId);

    private static IQueryable<InitialMarketCatalogueRequestEntity> ForRequest(PlatformDbContext db, Guid id, long requestId) =>
        db.InitialMarketCatalogueRequests.Where(item => item.BrokerEnvironmentId == id && item.RequestId == requestId);

    private static bool IsActive(InitialMarketCatalogueState state) =>
        state is not (InitialMarketCatalogueState.Completed or InitialMarketCatalogueState.Failed);

    private static InitialMarketCatalogueStatus? ToStatus(InitialMarketCatalogueRequestEntity? row) =>
        row is null ? null : new(row.State, row.UpdatedAtUtc, row.NextWindowOpeningUtc, row.Failure, row.RequestId);
}
