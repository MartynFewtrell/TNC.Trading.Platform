using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

internal sealed class EfMarketCategoryInstrumentCycleStore(
    PlatformDbContext dbContext,
    IAppliedBrokerEnvironmentContextResolver? contextResolver = null,
    TimeProvider? timeProvider = null) : IMarketCategoryInstrumentCycleStore
{
    private const int MaximumAttempts = 3;
    private static readonly HashSet<string> SafeErrors = new(StringComparer.Ordinal)
    {
        "ProviderUnavailable", "InvalidResponse", "BudgetExhausted", "WindowClosed", "Conflict", "UnexpectedFailure",
        nameof(MarketCategoryPrerequisiteSetup.MissingCredentials),
        nameof(MarketCategoryPrerequisiteSetup.AllowanceUnavailable),
        nameof(MarketCategoryPrerequisiteSetup.AllowanceZero)
    };
    private TimeProvider Clock => timeProvider ?? TimeProvider.System;

    public async Task<MarketCategoryInstrumentSlotProgress?> GetLatestProgressAsync(
        BrokerEnvironmentKind environment,
        CancellationToken cancellationToken)
    {
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        var latest = await dbContext.InstrumentCollectionCycleStates.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .OrderByDescending(item => item.TradingDay)
            .ThenByDescending(item => item.ScheduledSlot)
            .Select(item => new
            {
                item.TradingDay,
                item.ScheduledSlot,
                item.ScheduleRevision,
                item.Outcome
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (latest is null || latest.Outcome is "Running" or "Pending")
        {
            return null;
        }

        var frequency = await dbContext.InstrumentCollectionSettings.AsNoTracking()
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .Select(item => new { item.CurrentUpdatesPerDay, item.PendingUpdatesPerDay, item.PendingEffectiveTradingDay })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var effectiveFrequency = frequency is null
            ? 1
            : frequency.PendingUpdatesPerDay is not null
                && frequency.PendingEffectiveTradingDay is not null
                && latest.TradingDay >= frequency.PendingEffectiveTradingDay
                    ? frequency.PendingUpdatesPerDay.Value
                    : frequency.CurrentUpdatesPerDay;
        return new(
            latest.TradingDay,
            latest.ScheduledSlot,
            effectiveFrequency,
            latest.ScheduleRevision.ToString(CultureInfo.InvariantCulture));
    }

    public Task<long?> TryAcquireLeaseAsync(
        MarketCategoryInstrumentCycleLease lease,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken) =>
        TryAcquireLeaseAsync(
            lease.BrokerEnvironment,
            lease.TradingDay,
            lease.ScheduledSlot,
            lease.ScheduleRevision,
            lease.Owner,
            nowUtc,
            leaseDuration,
            cancellationToken,
            lease.WindowEndUtc);

    public Task<bool> TryRenewLeaseAsync(
        MarketCategoryInstrumentCycleLease lease,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken) =>
        TryRenewLeaseAsync(
            lease.BrokerEnvironment,
            lease.TradingDay,
            lease.ScheduledSlot,
            lease.Owner,
            lease.Fence,
            nowUtc,
            leaseDuration,
            cancellationToken,
            lease.WindowEndUtc);

    public Task<bool> TryBeginCategoryPrerequisiteAsync(
        MarketCategoryInstrumentCycleLease lease,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        TryBeginCategoryPrerequisiteAsync(
            lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, lease.Owner, lease.Fence,
            nowUtc, cancellationToken, lease.WindowEndUtc);

    public Task<bool> TryReserveCategoryAttemptAsync(
        MarketCategoryInstrumentCycleLease lease,
        string categoryCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        TryReserveCategoryAttemptAsync(
            lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, categoryCode, lease.Owner, lease.Fence,
            nowUtc, cancellationToken, lease.WindowEndUtc);

    public Task<MarketCategoryInstrumentCategoryAdmission> AdmitCategoryAsync(
        MarketCategoryInstrumentCycleLease lease, string categoryCode, long catalogueRevision,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        ReserveCategoryCoreAsync(lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, categoryCode,
            lease.Owner, lease.Fence, nowUtc, cancellationToken, lease.WindowEndUtc, catalogueRevision);

    public async Task<bool> HasCompletedPrerequisiteAsync(MarketCategoryInstrumentCycleLease lease, CancellationToken cancellationToken)
    {
        var id = await ResolveEnvironmentIdAsync(lease.BrokerEnvironment, cancellationToken).ConfigureAwait(false);
        return await dbContext.InstrumentCollectionCycleStates.AsNoTracking().AnyAsync(item =>
            item.BrokerEnvironmentId == id && item.TradingDay == lease.TradingDay && item.ScheduledSlot == lease.ScheduledSlot
            && item.LeaseOwner == lease.Owner && item.LeaseFence == lease.Fence && item.CategoryPrerequisite == "Succeeded",
            cancellationToken).ConfigureAwait(false);
    }

    // Both durable claim types are checked under the environment catalogue/queue lock.
    internal static IQueryable<string> LiveScheduledCategories(PlatformDbContext db, Guid id, DateTimeOffset now) =>
        from attempt in db.InstrumentCollectionCategoryAttempts
        join cycle in db.InstrumentCollectionCycleStates
            on new { attempt.BrokerEnvironmentId, attempt.TradingDay, attempt.ScheduledSlot }
            equals new { cycle.BrokerEnvironmentId, cycle.TradingDay, cycle.ScheduledSlot }
        where attempt.BrokerEnvironmentId == id && attempt.State == "Running" && attempt.LeaseFence == cycle.LeaseFence
            && cycle.Outcome == "Running" && cycle.LeaseOwner != null && cycle.LeaseExpiresAtUtc > now
        select attempt.CategoryCode;

    public Task<bool> CompleteCategoryPrerequisiteAsync(
        MarketCategoryInstrumentCycleLease lease,
        DateTimeOffset nowUtc,
        bool succeeded,
        string? safeError,
        CancellationToken cancellationToken) =>
        CompleteCategoryPrerequisiteAsync(
            lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, lease.Owner, lease.Fence,
            nowUtc, succeeded, safeError, cancellationToken, lease.WindowEndUtc);

    public Task<bool> CompleteCategoryAttemptAsync(
        MarketCategoryInstrumentCycleLease lease,
        string categoryCode,
        DateTimeOffset nowUtc,
        bool succeeded,
        string? safeError,
        CancellationToken cancellationToken) =>
        CompleteCategoryAttemptAsync(
            lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, categoryCode, lease.Owner, lease.Fence,
            nowUtc, succeeded, safeError, cancellationToken, lease.WindowEndUtc);

    public async Task<bool> HasRequestBudgetAsync(
        MarketCategoryInstrumentCycleLease lease,
        CancellationToken cancellationToken)
    {
        var environmentId = await ResolveEnvironmentIdAsync(lease.BrokerEnvironment, cancellationToken).ConfigureAwait(false);
        var allowance = await ReadBudgetCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false);
        var used = await ReadBudgetUsageAsync(environmentId, lease.TradingDay, cancellationToken).ConfigureAwait(false);
        var current = await FindCycleAsync(environmentId, lease.TradingDay, lease.ScheduledSlot, cancellationToken).ConfigureAwait(false);
        return allowance is > 0
            && used < allowance.Value
            && OwnsLiveLease(current, lease.Owner, lease.Fence, Clock.GetUtcNow().ToUniversalTime())
            && Clock.GetUtcNow().ToUniversalTime() < lease.WindowEndUtc;
    }

    public Task<bool> CompleteCycleAsync(
        MarketCategoryInstrumentCycleLease lease,
        DateTimeOffset nowUtc,
        string outcome,
        CancellationToken cancellationToken) =>
        CompleteCycleAsync(
            lease.BrokerEnvironment, lease.TradingDay, lease.ScheduledSlot, lease.Owner, lease.Fence,
            nowUtc, outcome, cancellationToken);

    public async Task RecordMissedSlotsAsync(
        MarketCategoryInstrumentCycleLease lease,
        IReadOnlyList<int> missedSlotIndexes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(missedSlotIndexes);
        if (missedSlotIndexes.Any(slot => slot < 0 || slot >= lease.ScheduledSlot || slot > 3))
        {
            throw new ArgumentOutOfRangeException(nameof(missedSlotIndexes));
        }

        var environmentId = await ResolveEnvironmentIdAsync(lease.BrokerEnvironment, cancellationToken).ConfigureAwait(false);
        foreach (var missedSlot in missedSlotIndexes.Distinct())
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await AcquireCycleLockAsync(environmentId, lease.TradingDay, missedSlot, cancellationToken).ConfigureAwait(false);
            var state = await FindCycleAsync(environmentId, lease.TradingDay, missedSlot, cancellationToken).ConfigureAwait(false);
            if (state is null)
            {
                dbContext.InstrumentCollectionCycleStates.Add(new InstrumentCollectionCycleStateEntity
                {
                    BrokerEnvironmentId = environmentId,
                    TradingDay = lease.TradingDay,
                    ScheduledSlot = missedSlot,
                    ScheduleRevision = lease.ScheduleRevision,
                    Outcome = "Skipped",
                    CategoryPrerequisite = "Skipped"
                });
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (state.ScheduleRevision == lease.ScheduleRevision
                && state.Outcome is "Pending" or "Running")
            {
                state.Outcome = "Skipped";
                state.CategoryPrerequisite = "Skipped";
                state.LeaseOwner = null;
                state.LeaseExpiresAtUtc = null;
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task<long?> TryAcquireLeaseAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        long scheduleRevision,
        Guid leaseOwner,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        ValidateLeaseRequest(scheduledSlot, scheduleRevision, leaseOwner, nowUtc, leaseDuration);
        if (windowEndUtc is { } windowEnd && (windowEnd.Offset != TimeSpan.Zero || nowUtc >= windowEnd))
        {
            return null;
        }
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        // Defer through the existing lease-contention path without marking the slot
        // observed or starting a prerequisite while a first-load download owns admission.
        await AcquireCoordinationLockAsync(environmentId, cancellationToken).ConfigureAwait(false);
        var admissionTime = timeProvider?.GetUtcNow().ToUniversalTime() ?? nowUtc;
        if (await dbContext.InitialMarketCatalogueRequests.AnyAsync(item =>
                item.BrokerEnvironmentId == environmentId && item.State == InitialMarketCatalogueState.Running
                && item.LeaseExpiresAtUtc > admissionTime, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var state = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            state = new InstrumentCollectionCycleStateEntity
            {
                BrokerEnvironmentId = environmentId,
                TradingDay = tradingDay,
                ScheduledSlot = scheduledSlot,
                ScheduleRevision = scheduleRevision
            };
            dbContext.InstrumentCollectionCycleStates.Add(state);
        }
        else if (state.ScheduleRevision != scheduleRevision
            || state.Outcome is "Completed" or "Skipped" or "Idle"
            || (state.LeaseOwner is not null && state.LeaseExpiresAtUtc > nowUtc))
        {
            return null;
        }

        state.LeaseFence = checked(state.LeaseFence + 1);
        state.LeaseOwner = leaseOwner;
        state.LeaseExpiresAtUtc = BoundExpiry(nowUtc.Add(leaseDuration), windowEndUtc);
        state.Outcome = "Running";
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return state.LeaseFence;
    }

    internal async Task<bool> TryRenewLeaseAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        ValidateLeaseRequest(scheduledSlot, 0, leaseOwner, nowUtc, leaseDuration);
        if (windowEndUtc is { } windowEnd && (windowEnd.Offset != TimeSpan.Zero || nowUtc >= windowEnd))
        {
            return false;
        }
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (timeProvider is not null && windowEndUtc is not null)
        {
            nowUtc = Clock.GetUtcNow().ToUniversalTime();
            if (nowUtc >= windowEndUtc)
            {
                return false;
            }
        }
        var state = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(state, leaseOwner, leaseFence, nowUtc))
        {
            return false;
        }

        state!.LeaseExpiresAtUtc = BoundExpiry(nowUtc.Add(leaseDuration), windowEndUtc);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> TryBeginCategoryPrerequisiteAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        if (windowEndUtc is { } windowEnd && nowUtc >= windowEnd)
        {
            return false;
        }

        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var state = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(state, leaseOwner, leaseFence, nowUtc)
            || state!.CategoryPrerequisite is "Succeeded"
            || (state.CategoryPrerequisite == "Running" && state.CategoryPrerequisiteLeaseFence == leaseFence)
            || state.CategoryPrerequisiteAttempts >= MaximumAttempts)
        {
            return false;
        }

        state.CategoryPrerequisiteAttempts++;
        state.CategoryPrerequisite = "Running";
        state.CategoryPrerequisiteLeaseFence = leaseFence;
        state.Outcome = "Running";
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> TryReserveCategoryAttemptAsync(
        BrokerEnvironmentKind environment, DateOnly tradingDay, int scheduledSlot, string categoryCode,
        Guid leaseOwner, long leaseFence, DateTimeOffset nowUtc, CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null) =>
        (await ReserveCategoryCoreAsync(environment, tradingDay, scheduledSlot, categoryCode, leaseOwner, leaseFence,
            nowUtc, cancellationToken, windowEndUtc, null).ConfigureAwait(false)).Kind
        == MarketCategoryInstrumentCategoryAdmissionKind.Acquired;

    private async Task<MarketCategoryInstrumentCategoryAdmission> ReserveCategoryCoreAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        string categoryCode,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc,
        long? catalogueRevision)
    {
        if (windowEndUtc is { } windowEnd && nowUtc >= windowEnd)
        {
            return new(MarketCategoryInstrumentCategoryAdmissionKind.Unavailable);
        }

        ValidateCategoryCode(categoryCode);
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCoordinationLockAsync(environmentId, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (catalogueRevision is not null)
        {
            nowUtc = Clock.GetUtcNow().ToUniversalTime();
        }
        var cycle = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(cycle, leaseOwner, leaseFence, nowUtc) || cycle!.CategoryPrerequisite != "Succeeded"
            || nowUtc >= windowEndUtc
            || catalogueRevision is { } revision && !await HasCurrentCatalogueAsync(environmentId, categoryCode, revision, cancellationToken).ConfigureAwait(false))
        {
            return new(MarketCategoryInstrumentCategoryAdmissionKind.Unavailable);
        }

        if (catalogueRevision is not null && await dbContext.MarketCategoryInstrumentCatalogStates.AnyAsync(state =>
                state.BrokerEnvironmentId == environmentId && state.CategoryCode == categoryCode
                && dbContext.MarketCategoryInstrumentCollectionRuns.Any(run => run.CollectionId == state.CollectionId
                    && run.IsComplete && run.TradingDay == tradingDay && run.ScheduledSlot == scheduledSlot),
                cancellationToken).ConfigureAwait(false))
        {
            return new(MarketCategoryInstrumentCategoryAdmissionKind.Covered);
        }

        if (await EfMarketCategoryInstrumentCollectionRequestStore.ActiveRequests(dbContext, environmentId).AnyAsync(item =>
                item.CategoryCode == categoryCode && item.State == MarketCategoryInstrumentRequestState.Running
                && item.LeaseExpiresAtUtc > nowUtc, cancellationToken).ConfigureAwait(false)
            || await LiveScheduledCategories(dbContext, environmentId, nowUtc).ContainsAsync(categoryCode, cancellationToken).ConfigureAwait(false))
        {
            return new(MarketCategoryInstrumentCategoryAdmissionKind.Contended);
        }

        var attempt = await FindCategoryAttemptAsync(dbContext, environmentId, tradingDay, scheduledSlot, categoryCode, cancellationToken)
            .ConfigureAwait(false);
        if (attempt is null)
        {
            attempt = new InstrumentCollectionCategoryAttemptEntity
            {
                BrokerEnvironmentId = environmentId,
                TradingDay = tradingDay,
                ScheduledSlot = scheduledSlot,
                CategoryCode = categoryCode
            };
            dbContext.InstrumentCollectionCategoryAttempts.Add(attempt);
        }

        if (attempt.State == "Succeeded"
            || (attempt.State == "Running" && attempt.LeaseFence == leaseFence)
            || (catalogueRevision is not null && attempt.State == "Failed" && attempt.LeaseFence != leaseFence)
            || attempt.Attempts >= MaximumAttempts)
        {
            return new(MarketCategoryInstrumentCategoryAdmissionKind.Unavailable);
        }

        attempt.Attempts++;
        attempt.State = "Running";
        attempt.LeaseFence = leaseFence;
        attempt.SafeError = null;
        attempt.UpdatedAtUtc = nowUtc.ToUniversalTime();
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(MarketCategoryInstrumentCategoryAdmissionKind.Acquired, attempt.Attempts, environmentId);
    }

    internal async Task<MarketCategoryInstrumentFailureCategory?> CheckDailyRequestBudgetFitAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        long freshAttemptCost,
        long remainingAttemptCost,
        CancellationToken cancellationToken,
        Guid? expectedInitialCatalogueEnvironmentId = null)
    {
        var environmentId = expectedInitialCatalogueEnvironmentId
            ?? await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await MarketCategoryInstrumentSqlLock.AcquireAsync(
            dbContext, GetBudgetLockResource(environmentId, tradingDay), "Shared", cancellationToken).ConfigureAwait(false);
        var capacity = await ReadBudgetCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false);
        var usedToday = await ReadBudgetUsageAsync(environmentId, tradingDay, cancellationToken).ConfigureAwait(false);
        await EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, contextResolver, environmentId, environment, null, cancellationToken,
            reportEnvironmentChange: expectedInitialCatalogueEnvironmentId is not null).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        if (capacity is null)
        {
            return MarketCategoryInstrumentFailureCategory.AllowanceUnavailable;
        }

        if (capacity <= 0)
        {
            return MarketCategoryInstrumentFailureCategory.AllowanceZero;
        }

        if (freshAttemptCost > capacity.Value)
        {
            return MarketCategoryInstrumentFailureCategory.AllowanceTooSmall;
        }

        return remainingAttemptCost > Math.Max(0L, capacity.Value - usedToday)
            ? MarketCategoryInstrumentFailureCategory.AllowanceExceeded
            : null;
    }

    internal async Task<MarketCategoryInstrumentCallAdmission> CheckInstrumentCallAsync(
        BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext admission,
        IMarketCategoryInstrumentScheduleGuard guard, bool charge, CancellationToken token)
    {
        MarketCategoryInstrumentCallAdmission Inactive() =>
            new(null, admission.ScheduleCancellationToken.IsCancellationRequested
                || admission.ScheduleWindowEndUtc <= Clock.GetUtcNow()
                || admission.CallDeadlineUtc <= Clock.GetUtcNow()
                ? MarketCategoryInstrumentFailureCategory.ScheduleClosed
                : MarketCategoryInstrumentFailureCategory.LeaseLost);
        MarketCategoryInstrumentCallAdmission Closed() => new(null, MarketCategoryInstrumentFailureCategory.ScheduleClosed);
        if (admission.CategoryCode is not { } code || admission.CategorySnapshotRevision is not { } revision
            || admission.ScheduleWindowEndUtc is not { } windowEnd || admission.IsManualOperation)
        {
            return Inactive();
        }

        var id = await ResolveEnvironmentIdAsync(environment, token).ConfigureAwait(false);
        var request = admission.RequestClaim;
        if ((request?.BrokerEnvironmentId ?? admission.BrokerEnvironmentId) != id
            || request is not null && (request.Environment != environment || request.CategoryCode != code
                || request.CategorySnapshotRevision != revision || request.Owner != admission.LeaseOwner || request.Fence != admission.LeaseFence))
        {
            return new(null, MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment);
        }

        // Lock order: catalogue/queue, daily allowance, then slot. No transaction escapes this method.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, token).ConfigureAwait(false);
        await AcquireCoordinationLockAsync(id, token).ConfigureAwait(false);
        if (charge)
        {
            await MarketCategoryInstrumentSqlLock.AcquireAsync(dbContext, GetBudgetLockResource(id, admission.TradingDay),
                "Exclusive", token).ConfigureAwait(false);
        }

        if (await guard.GetActiveSlotAsync(environment, admission, token).ConfigureAwait(false) is not { } slot)
        {
            return Closed();
        }

        await AcquireCycleLockAsync(id, admission.TradingDay, slot, token).ConfigureAwait(false);
        var deadline = BoundExpiry(windowEnd, admission.CallDeadlineUtc);
        var now = Clock.GetUtcNow().ToUniversalTime();
        if (now >= deadline || admission.ScheduleCancellationToken.IsCancellationRequested)
        {
            return Closed();
        }

        var cycle = await FindCycleAsync(id, admission.TradingDay, slot, token).ConfigureAwait(false);
        DateTimeOffset expiry;
        if (request is not null)
        {
            var validUntil = await EfMarketCategoryInstrumentCollectionRequestStore.CurrentCatalogueClaim(dbContext, request, now)
                .Select(item => item.LeaseExpiresAtUtc).SingleOrDefaultAsync(token).ConfigureAwait(false);
            if (validUntil is not { } currentExpiry)
            {
                return Inactive();
            }

            expiry = charge ? BoundExpiry(now.AddMinutes(2), deadline) : BoundExpiry(currentExpiry, deadline);
        }
        else
        {
            if (slot != admission.ScheduledSlot || admission.CategoryAttempt is not { } attemptNumber
                || !OwnsLiveLease(cycle, admission.LeaseOwner, admission.LeaseFence, now) || cycle!.Outcome != "Running"
                || cycle.CategoryPrerequisite != "Succeeded" || cycle.ScheduleRevision != admission.ScheduleRevision
                || !await HasCurrentCatalogueAsync(id, code, revision, token).ConfigureAwait(false)
                || !await dbContext.InstrumentCollectionCategoryAttempts.AnyAsync(item => item.BrokerEnvironmentId == id
                    && item.TradingDay == admission.TradingDay && item.ScheduledSlot == slot && item.CategoryCode == code
                    && item.LeaseFence == admission.LeaseFence && item.Attempts == attemptNumber && item.State == "Running", token).ConfigureAwait(false))
            {
                return Inactive();
            }

            expiry = charge ? BoundExpiry(now.AddMinutes(2), deadline) : BoundExpiry(cycle.LeaseExpiresAtUtc!.Value, deadline);
        }

        await EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, contextResolver, id, environment, admission.AppliedEndpointProfile, token).ConfigureAwait(false);
        if (!charge)
        {
            return Clock.GetUtcNow().ToUniversalTime() < expiry ? new(expiry, null) : Inactive();
        }

        var capacity = await ReadBudgetCapacityAsync(id, token).ConfigureAwait(false);
        if (capacity is null or <= 0)
        {
            return new(null, capacity is null ? MarketCategoryInstrumentFailureCategory.AllowanceUnavailable
                : MarketCategoryInstrumentFailureCategory.AllowanceZero);
        }
        if (await ReadBudgetUsageAsync(id, admission.TradingDay, token).ConfigureAwait(false) >= capacity.Value)
        {
            return new(null, MarketCategoryInstrumentFailureCategory.AllowanceExceeded);
        }

        var renewAt = Clock.GetUtcNow().ToUniversalTime();
        if (renewAt >= expiry || (request is null && cycle!.LeaseExpiresAtUtc <= renewAt))
        {
            return Inactive();
        }

        // The call stops at the window boundary; the current request owner can still record its
        // outcome afterwards, but cannot make another call or publish outside the guarded window.
        if (request is not null && await EfMarketCategoryInstrumentCollectionRequestStore.CurrentCatalogueClaim(dbContext, request, renewAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LeaseExpiresAtUtc, now.AddMinutes(2)), token).ConfigureAwait(false) != 1)
        {
            return Inactive();
        }

        if (cycle is null)
        {
            cycle = new()
            {
                BrokerEnvironmentId = id,
                TradingDay = admission.TradingDay,
                ScheduledSlot = slot,
                ScheduleRevision = admission.ScheduleRevision
            };
            dbContext.InstrumentCollectionCycleStates.Add(cycle);
        }
        if (request is null)
        {
            cycle.LeaseExpiresAtUtc = expiry;
        }

        cycle.UsedRequestBudget = checked(cycle.UsedRequestBudget + 1);
        try
        {
            await dbContext.SaveChangesAsync(token).ConfigureAwait(false);
            if (await guard.GetActiveSlotAsync(environment, admission, token).ConfigureAwait(false) is null
                || Clock.GetUtcNow().ToUniversalTime() >= expiry)
            {
                dbContext.ChangeTracker.Clear();
                return Inactive();
            }

            await transaction.CommitAsync(token).ConfigureAwait(false);
            return new(expiry, null);
        }
        catch
        {
            dbContext.ChangeTracker.Clear();
            throw;
        }
    }

    internal async Task<bool> TryConsumeRequestBudgetAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        int requestCount,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null) =>
        await ReserveCycleBudgetAsync(environment, tradingDay, scheduledSlot, leaseOwner, leaseFence,
            nowUtc, requestCount, cancellationToken, windowEndUtc).ConfigureAwait(false) is null;

    internal async Task<MarketCategoryInstrumentFailureCategory?> ReserveCycleBudgetAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        int requestCount,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        if (requestCount < 1 || (windowEndUtc is { } windowEnd && nowUtc >= windowEnd))
        {
            return MarketCategoryInstrumentFailureCategory.ScheduleClosed;
        }

        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await MarketCategoryInstrumentSqlLock.AcquireAsync(
            dbContext, GetBudgetLockResource(environmentId, tradingDay), "Exclusive", cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var cycle = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(cycle, leaseOwner, leaseFence, nowUtc))
        {
            return MarketCategoryInstrumentFailureCategory.LeaseLost;
        }

        var dailyRequestAllowance = await ReadBudgetCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false);
        if (dailyRequestAllowance is null or <= 0)
        {
            return dailyRequestAllowance is null ? MarketCategoryInstrumentFailureCategory.AllowanceUnavailable
                : MarketCategoryInstrumentFailureCategory.AllowanceZero;
        }

        var usedToday = await ReadBudgetUsageAsync(environmentId, tradingDay, cancellationToken).ConfigureAwait(false);
        if (usedToday + requestCount > dailyRequestAllowance.Value)
        {
            return MarketCategoryInstrumentFailureCategory.AllowanceExceeded;
        }

        cycle!.UsedRequestBudget = checked(cycle.UsedRequestBudget + requestCount);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    public Task<bool> TryConsumeManualRequestBudgetAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        long scheduleRevision,
        DateTimeOffset nowUtc,
        DateTimeOffset windowEndUtc,
        int requestCount,
        CancellationToken cancellationToken) =>
        TryConsumeManualRequestBudgetAsync(environment, tradingDay, scheduledSlot, scheduleRevision, nowUtc,
            windowEndUtc, requestCount, cancellationToken, null, null);

    internal async Task<bool> TryConsumeManualRequestBudgetAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        long scheduleRevision,
        DateTimeOffset nowUtc,
        DateTimeOffset windowEndUtc,
        int requestCount,
        CancellationToken cancellationToken,
        MarketCategoryInstrumentRequestBudgetContext? initialContext,
        IMarketCategoryInstrumentScheduleGuard? initialGuard)
    {
        if (scheduledSlot is < 0 or > 3
            || scheduleRevision <= 0
            || requestCount < 1
            || nowUtc.Offset != TimeSpan.Zero
            || windowEndUtc.Offset != TimeSpan.Zero
            || nowUtc >= windowEndUtc)
        {
            return false;
        }

        var initialClaim = initialContext?.InitialCatalogueClaim;
        var environmentId = initialClaim?.BrokerEnvironmentId
            ?? await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        if (initialClaim is not null)
        {
            await EfInitialMarketCatalogueRequestStore.LockCatalogueAsync(dbContext, environmentId, cancellationToken).ConfigureAwait(false);
        }

        await MarketCategoryInstrumentSqlLock.AcquireAsync(
            dbContext, GetBudgetLockResource(environmentId, tradingDay), "Exclusive", cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (initialClaim is not null)
        {
            if (!await EfInitialMarketCatalogueRequestStore.RunningClaim(dbContext, initialClaim, Clock.GetUtcNow().ToUniversalTime())
                    .AnyAsync(cancellationToken).ConfigureAwait(false)
                || await EfInitialMarketCatalogueRequestStore.HasSnapshotAsync(dbContext, environmentId, cancellationToken).ConfigureAwait(false))
            {
                throw new InitialMarketCatalogueClaimLostException();
            }

            await VerifyInitialCallAsync().ConfigureAwait(false);
        }

        var dailyRequestAllowance = await ReadBudgetCapacityAsync(environmentId, cancellationToken).ConfigureAwait(false);
        if (dailyRequestAllowance is null or <= 0)
        {
            return false;
        }

        var usedToday = await ReadBudgetUsageAsync(environmentId, tradingDay, cancellationToken).ConfigureAwait(false);
        if (usedToday + requestCount > dailyRequestAllowance.Value)
        {
            return false;
        }

        var cycle = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (cycle is null)
        {
            cycle = new InstrumentCollectionCycleStateEntity
            {
                BrokerEnvironmentId = environmentId,
                TradingDay = tradingDay,
                ScheduledSlot = scheduledSlot,
                ScheduleRevision = scheduleRevision
            };
            dbContext.InstrumentCollectionCycleStates.Add(cycle);
        }

        cycle.UsedRequestBudget = checked(cycle.UsedRequestBudget + requestCount);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (initialClaim is not null)
        {
            await VerifyInitialCallAsync().ConfigureAwait(false);
        }
        else
        {
            await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        }

        if (Clock.GetUtcNow().ToUniversalTime() >= windowEndUtc)
        {
            throw initialClaim is null
                ? new InvalidOperationException("The Trading window closed before request budget reservation.")
                : new MarketCategoryInstrumentScheduleClosedException();
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;

        async Task VerifyInitialCallAsync()
        {
            await EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
                dbContext, contextResolver, environmentId, environment, initialContext!.AppliedEndpointProfile,
                cancellationToken, reportEnvironmentChange: true).ConfigureAwait(false);
            if (initialGuard is null
                || !await initialGuard.IsStillActiveAsync(environment, initialContext!, cancellationToken).ConfigureAwait(false)
                || Clock.GetUtcNow().ToUniversalTime() >= initialClaim!.ExpiresAtUtc)
            {
                throw new MarketCategoryInstrumentScheduleClosedException();
            }
        }
    }

    internal async Task<bool> CompleteCategoryPrerequisiteAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        bool succeeded,
        string? safeError,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        if (succeeded && windowEndUtc is { } windowEnd && nowUtc >= windowEnd)
        {
            return false;
        }

        ValidateSafeError(safeError);
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var state = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(state, leaseOwner, leaseFence, nowUtc)
            || state!.CategoryPrerequisite != "Running"
            || state.CategoryPrerequisiteLeaseFence != leaseFence)
        {
            return false;
        }

        var waitingForSetup = !succeeded && safeError is (
            nameof(MarketCategoryPrerequisiteSetup.MissingCredentials)
            or nameof(MarketCategoryPrerequisiteSetup.AllowanceUnavailable)
            or nameof(MarketCategoryPrerequisiteSetup.AllowanceZero));
        state.CategoryPrerequisite = succeeded ? "Succeeded" : waitingForSetup ? "Pending" : "Failed";
        state.CategoryPrerequisiteSafeError = succeeded ? null : safeError;
        if (waitingForSetup)
        {
            // Release the fenced lease atomically with the non-observed outcome. Keep attempt and budget accounting.
            state.Outcome = "Pending";
            state.LeaseOwner = null;
            state.LeaseExpiresAtUtc = null;
        }
        else if (!succeeded)
        {
            state.Outcome = "Failed";
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> CompleteCategoryAttemptAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        string categoryCode,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        bool succeeded,
        string? safeError,
        CancellationToken cancellationToken,
        DateTimeOffset? windowEndUtc = null)
    {
        if (succeeded && windowEndUtc is { } windowEnd && nowUtc >= windowEnd)
        {
            return false;
        }

        ValidateCategoryCode(categoryCode);
        ValidateSafeError(safeError);
        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var cycle = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var attempt = await FindCategoryAttemptAsync(dbContext, environmentId, tradingDay, scheduledSlot, categoryCode, cancellationToken)
            .ConfigureAwait(false);
        if (!OwnsLiveLease(cycle, leaseOwner, leaseFence, nowUtc)
            || attempt is null
            || attempt.State != "Running"
            || attempt.LeaseFence != leaseFence)
        {
            return false;
        }

        attempt.State = succeeded ? "Succeeded" : "Failed";
        attempt.SafeError = safeError;
        attempt.UpdatedAtUtc = nowUtc.ToUniversalTime();
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> CompleteCycleAsync(
        BrokerEnvironmentKind environment,
        DateOnly tradingDay,
        int scheduledSlot,
        Guid leaseOwner,
        long leaseFence,
        DateTimeOffset nowUtc,
        string outcome,
        CancellationToken cancellationToken)
    {
        if (outcome is not ("Completed" or "Skipped" or "Failed" or "Idle" or "Pending"))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        var environmentId = await ResolveEnvironmentIdAsync(environment, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await AcquireCycleLockAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        var state = await FindCycleAsync(environmentId, tradingDay, scheduledSlot, cancellationToken).ConfigureAwait(false);
        if (!OwnsLiveLease(state, leaseOwner, leaseFence, nowUtc))
        {
            return false;
        }

        if (outcome == "Completed"
            && (state!.CategoryPrerequisite != "Succeeded"
                || await dbContext.InstrumentCollectionCategoryAttempts.AnyAsync(
                    item => item.BrokerEnvironmentId == environmentId
                        && item.TradingDay == tradingDay
                        && item.ScheduledSlot == scheduledSlot
                        && item.LeaseFence == leaseFence
                        && item.State == "Running",
                    cancellationToken).ConfigureAwait(false)))
        {
            return false;
        }

        state!.Outcome = outcome;
        state.LeaseOwner = null;
        state.LeaseExpiresAtUtc = null;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAppliedAsync(environmentId, environment, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private Task AcquireCycleLockAsync(Guid environmentId, DateOnly tradingDay, int scheduledSlot, CancellationToken cancellationToken) =>
        MarketCategoryInstrumentSqlLock.AcquireAsync(
            dbContext, GetCycleLockResource(environmentId, tradingDay, scheduledSlot), "Exclusive", cancellationToken);

    private Task AcquireCoordinationLockAsync(Guid environmentId, CancellationToken cancellationToken) =>
        MarketCategoryInstrumentSqlLock.AcquireAsync(dbContext, $"MarketCategoryInstruments/{environmentId:N}", "Exclusive", cancellationToken);

    private Task<bool> HasCurrentCatalogueAsync(Guid id, string code, long revision, CancellationToken token) =>
        dbContext.MarketCategoryCatalogStates.AnyAsync(catalogue => catalogue.BrokerEnvironmentId == id && catalogue.Revision == revision
            && dbContext.MarketCategories.Any(category => category.BrokerEnvironmentId == id && category.Code == code), token);

    private static DateTimeOffset BoundExpiry(DateTimeOffset expiry, DateTimeOffset? deadline) =>
        deadline is { } end && end < expiry ? end : expiry;

    private Task VerifyAppliedAsync(Guid environmentId, BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
        EfMarketCategoryInstrumentEnvironmentResolver.VerifyAppliedAtCommitAsync(
            dbContext, contextResolver, environmentId, environment, null, cancellationToken);

    private static string GetCycleLockResource(Guid environmentId, DateOnly tradingDay, int slot) =>
        $"InstrumentCycle/{environmentId:N}/{tradingDay:yyyyMMdd}/{slot}";

    private static string GetBudgetLockResource(Guid environmentId, DateOnly tradingDay) =>
        $"InstrumentBudget/{environmentId:N}/{tradingDay:yyyyMMdd}";

    private Task<int?> ReadBudgetCapacityAsync(Guid environmentId, CancellationToken cancellationToken) =>
        dbContext.InstrumentCollectionSettings
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .Select(item => item.ApprovedNonTradingDailyRequestAllowance)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<long> ReadBudgetUsageAsync(Guid environmentId, DateOnly tradingDay, CancellationToken cancellationToken) =>
        await dbContext.InstrumentCollectionCycleStates
            .Where(item => item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay)
            .SumAsync(item => (long?)item.UsedRequestBudget, cancellationToken).ConfigureAwait(false) ?? 0L;

    internal static async Task<InstrumentCollectionCategoryAttemptEntity?> FindCategoryAttemptAsync(
        PlatformDbContext dbContext, Guid id, DateOnly day, int slot, string code, CancellationToken token)
    {
        var local = dbContext.InstrumentCollectionCategoryAttempts.Local.SingleOrDefault(item =>
            item.BrokerEnvironmentId == id && item.TradingDay == day && item.ScheduledSlot == slot && item.CategoryCode == code);
        if (local is not null)
        {
            dbContext.Entry(local).State = EntityState.Detached;
        }

        return await dbContext.InstrumentCollectionCategoryAttempts.SingleOrDefaultAsync(item =>
            item.BrokerEnvironmentId == id && item.TradingDay == day && item.ScheduledSlot == slot && item.CategoryCode == code,
            token).ConfigureAwait(false);
    }

    private async Task<InstrumentCollectionCycleStateEntity?> FindCycleAsync(
        Guid environmentId,
        DateOnly tradingDay,
        int scheduledSlot,
        CancellationToken cancellationToken)
    {
        var local = dbContext.InstrumentCollectionCycleStates.Local.SingleOrDefault(item =>
            item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay && item.ScheduledSlot == scheduledSlot);
        if (local is not null)
        {
            dbContext.Entry(local).State = EntityState.Detached;
        }

        return await dbContext.InstrumentCollectionCycleStates.SingleOrDefaultAsync(
            item => item.BrokerEnvironmentId == environmentId && item.TradingDay == tradingDay && item.ScheduledSlot == scheduledSlot,
            cancellationToken).ConfigureAwait(false);
    }

    private Task<Guid> ResolveEnvironmentIdAsync(BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
        EfMarketCategoryInstrumentEnvironmentResolver.ResolveAppliedIdAsync(dbContext, contextResolver, environment, cancellationToken);

    private static bool OwnsLiveLease(
        InstrumentCollectionCycleStateEntity? state,
        Guid owner,
        long fence,
        DateTimeOffset nowUtc) =>
        state is not null
        && state.LeaseOwner == owner
        && state.LeaseFence == fence
        && state.LeaseExpiresAtUtc > nowUtc;

    private static void ValidateLeaseRequest(int slot, long scheduleRevision, Guid owner, DateTimeOffset nowUtc, TimeSpan duration)
    {
        if (slot < 0 || scheduleRevision < 0 || owner == Guid.Empty || nowUtc.Offset != TimeSpan.Zero || duration <= TimeSpan.Zero)
        {
            throw new ArgumentException("A lease requires a non-negative slot and schedule revision, an owner, UTC time and positive duration.");
        }
    }

    private static void ValidateCategoryCode(string categoryCode)
    {
        if (string.IsNullOrWhiteSpace(categoryCode) || categoryCode.Length > 128)
        {
            throw new ArgumentException("A valid category code is required.", nameof(categoryCode));
        }
    }

    private static void ValidateSafeError(string? safeError)
    {
        if (safeError is not null && !SafeErrors.Contains(safeError))
        {
            throw new ArgumentException("Only a known redacted collection error code may be persisted.", nameof(safeError));
        }
    }
}
