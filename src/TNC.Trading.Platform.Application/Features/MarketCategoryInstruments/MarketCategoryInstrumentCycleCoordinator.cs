using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Runs one due slot, coordinating category prerequisite, independent category attempts and fenced publication.</summary>
internal sealed class MarketCategoryInstrumentCycleCoordinator(
    PlatformConfigurationService configurationService,
    IAppliedBrokerEnvironmentContextResolver appliedEnvironmentResolver,
    IMarketCategoryInstrumentFrequencyReader frequencyReader,
    IMarketCategoryInstrumentInterestReader interestReader,
    IMarketCategoryInstrumentCycleStore cycleStore,
    IMarketCategorySnapshotStore categorySnapshotStore,
    RefreshMarketCategoriesHandler refreshCategoriesHandler,
    IMarketCategoryInstrumentsGateway instrumentsGateway,
    IMarketCategoryInstrumentSnapshotWriter instrumentSnapshotWriter,
    MarketCategoryInstrumentSchedulePolicy schedulePolicy,
    IMarketCategoryInstrumentScheduleGuard scheduleGuard,
    MarketCategoryInstrumentCyclePolicy cyclePolicy,
    MarketCategoryInstrumentRetryPolicy retryPolicy,
    IMarketCategoryInstrumentClock clock,
    IPlatformApplicationLogger logger) : IMarketCategoryInstrumentCycleCoordinator
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ConfigurationRecheckInterval = TimeSpan.FromSeconds(30);

    public async Task<MarketCategoryInstrumentCycleResult> ExecuteDueCycleAsync(CancellationToken cancellationToken)
    {
        var nowUtc = clock.GetUtcNow().ToUniversalTime();
        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (!IsSupportedAppliedEnvironment(applied, out var environment))
        {
            return Poll("PausedUnsupportedEnvironment", nowUtc, 0, 0);
        }

        var configuration = await configurationService.GetRuntimeAsync(null, environment, cancellationToken).ConfigureAwait(false);
        MarketCategoryInstrumentFrequency frequency;
        try
        {
            frequency = await frequencyReader.ReadAsync(environment, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return Poll("PausedConfiguration", nowUtc, 0, 0);
        }

        var previousProgress = await cycleStore.GetLatestProgressAsync(environment, cancellationToken).ConfigureAwait(false);
        var decision = schedulePolicy.Evaluate(new(
            true,
            true,
            environment,
            configuration.TradingSchedule,
            frequency,
            previousProgress));
        var updatesPerDay = frequency.ForTradingDay(
            decision.TradingDay ?? GetTradingDayOrToday(configuration.TradingSchedule, nowUtc));
        var nextWake = schedulePolicy.GetNextWakeUpUtc(configuration.TradingSchedule, updatesPerDay);

        if (!decision.IsDue
            || decision.TradingDay is null
            || decision.SlotIndex is null
            || decision.ScheduleIdentity is null)
        {
            if (decision.TradingDay is { } missedDay && decision.ScheduleIdentity is { } missedScheduleIdentity)
            {
                var windowEndUtc = schedulePolicy.GetWindowEndUtc(configuration.TradingSchedule, missedDay)
                    ?? DateTimeOffset.MinValue;
                var missedLease = new MarketCategoryInstrumentCycleLease(
                    environment,
                    missedDay,
                    decision.SlotIndex ?? 0,
                    updatesPerDay,
                    MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(configuration.TradingSchedule),
                    Guid.NewGuid(),
                    0,
                    windowEndUtc,
                    applied!.EndpointProfile);
                await cycleStore.RecordMissedSlotsAsync(missedLease, decision.MissedSlotIndexes, cancellationToken).ConfigureAwait(false);
            }

            return new(
                decision.BlockReason?.ToString() ?? "NotDue",
                nextWake,
                0,
                0);
        }

        var day = decision.TradingDay.Value;
        var slot = decision.SlotIndex.Value;
        var windowEnd = schedulePolicy.GetWindowEndUtc(configuration.TradingSchedule, day)
            ?? DateTimeOffset.MinValue;
        if (nowUtc >= windowEnd)
        {
            return new("ScheduleClosed", nextWake, 0, 0);
        }

        var scheduleRevision = MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(configuration.TradingSchedule);
        var owner = Guid.NewGuid();
        var lease = new MarketCategoryInstrumentCycleLease(
            environment,
            day,
            slot,
            decision.EffectiveUpdatesPerDay!.Value,
            scheduleRevision,
            owner,
            0,
            windowEnd,
            applied!.EndpointProfile);
        await cycleStore.RecordMissedSlotsAsync(lease, decision.MissedSlotIndexes, cancellationToken).ConfigureAwait(false);
        // Poll stable missing setup without creating a cycle or spending an attempt.
        var setup = !configuration.Credentials.IsAuthenticationReady ? MarketCategoryPrerequisiteSetup.MissingCredentials
            : frequency.ApprovedNonTradingDailyRequestAllowance switch
            {
                null => MarketCategoryPrerequisiteSetup.AllowanceUnavailable,
                <= 0 => MarketCategoryPrerequisiteSetup.AllowanceZero,
                _ => (MarketCategoryPrerequisiteSetup?)null
            };
        if (setup is { } missingSetup)
        {
            return WaitForSetup(missingSetup, nextWake);
        }

        var fence = await cycleStore.TryAcquireLeaseAsync(lease, nowUtc, LeaseDuration, cancellationToken).ConfigureAwait(false);
        if (fence is null)
        {
            var recheck = clock.GetUtcNow().AddSeconds(3);
            return new("AlreadyObservedOrLeased", recheck < nextWake ? recheck : nextWake, 0, 0);
        }

        lease = lease with { Fence = fence.Value };
        var callDeadline = nextWake > nowUtc && nextWake < windowEnd ? nextWake : windowEnd;
        using var deadline = clock.CreateDeadlineCancellationSource(callDeadline - nowUtc);
        using var scheduleCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var scheduleToken = scheduleCancellation.Token;

        try
        {
            if (!await cycleStore.HasCompletedPrerequisiteAsync(lease, cancellationToken).ConfigureAwait(false))
            {
                var prerequisite = await RefreshCategoryPrerequisiteAsync(
                    lease, configuration.TradingSchedule, scheduleToken, cancellationToken).ConfigureAwait(false);
                if (prerequisite.Setup is { } lateSetup)
                {
                    return WaitForSetup(lateSetup, nextWake);
                }

                if (!prerequisite.Succeeded)
                {
                    await cycleStore.CompleteCycleAsync(lease, clock.GetUtcNow().ToUniversalTime(), "Failed", cancellationToken)
                        .ConfigureAwait(false);
                    return new("CategoryPrerequisiteFailed", nextWake, 0, 1);
                }
            }

            var categorySnapshot = await categorySnapshotStore.GetAsync(cancellationToken).ConfigureAwait(false);
            var interests = await interestReader.ReadAsync(environment, cancellationToken).ConfigureAwait(false);
            var plan = cyclePolicy.AfterCategoryRefresh(
                new MarketCategoriesRefreshOutcome.Saved(categorySnapshot ?? throw new InvalidOperationException(
                    "A successful category prerequisite did not produce a saved catalogue.")),
                interests.Interests);
            if (plan.Status == MarketCategoryInstrumentCyclePlanStatus.NoSelectedCurrentCategories)
            {
                await cycleStore.CompleteCycleAsync(lease, clock.GetUtcNow().ToUniversalTime(), "Idle", cancellationToken)
                    .ConfigureAwait(false);
                return new("IdleNoSelectedCurrentCategories", nextWake, 0, 0);
            }

            var completed = 0;
            var failed = 0;
            var providerPages = 0;
            var collectionIds = new List<Guid>();
            var cycleInterrupted = false;
            var pending = false;
            foreach (var categoryCode in plan.CategoriesToCollect)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (scheduleToken.IsCancellationRequested || !await CanContinueAsync(
                        lease, configuration.TradingSchedule, scheduleToken, cancellationToken).ConfigureAwait(false))
                {
                    failed++;
                    cycleInterrupted = true;
                    break;
                }

                var outcome = await CollectCategoryAsync(
                        lease,
                        categorySnapshot!.Revision,
                        categoryCode,
                        frequency.ForTradingDay(day),
                        configuration.TradingSchedule,
                        scheduleToken,
                        cancellationToken,
                        callDeadline).ConfigureAwait(false);
                if (outcome.Succeeded)
                {
                    completed++;
                    providerPages += outcome.ProviderPages;
                    if (outcome.CollectionId is { } collectionId)
                    {
                        collectionIds.Add(collectionId);
                    }
                }
                else if (outcome.Contended)
                {
                    pending = true;
                }
                else
                {
                    failed++;
                }
            }

            if (scheduleToken.IsCancellationRequested || cycleInterrupted)
            {
                await cycleStore.CompleteCycleAsync(
                    lease,
                    clock.GetUtcNow().ToUniversalTime(),
                    "Skipped",
                    cancellationToken).ConfigureAwait(false);
                return new(
                    scheduleToken.IsCancellationRequested ? "ScheduleClosed" : "CycleNoLongerActive",
                    nextWake,
                    completed,
                    failed,
                    providerPages,
                    collectionIds);
            }

            await cycleStore.CompleteCycleAsync(
                lease,
                clock.GetUtcNow().ToUniversalTime(),
                pending ? "Pending" : "Completed",
                cancellationToken).ConfigureAwait(false);
            return new(
                pending ? "CategoryClaimPending" : failed == 0 ? "Completed" : "CompletedWithCategoryFailures",
                pending && clock.GetUtcNow().AddSeconds(3) < nextWake ? clock.GetUtcNow().AddSeconds(3) : nextWake,
                completed,
                failed,
                providerPages,
                collectionIds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await cycleStore.CompleteCycleAsync(lease, clock.GetUtcNow().ToUniversalTime(), "Failed", CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException) when (scheduleToken.IsCancellationRequested)
        {
            await cycleStore.CompleteCycleAsync(lease, clock.GetUtcNow().ToUniversalTime(), "Skipped", cancellationToken)
                .ConfigureAwait(false);
            return new("ScheduleClosed", nextWake, 0, 1);
        }
    }

    private async Task<(bool Succeeded, MarketCategoryPrerequisiteSetup? Setup)> RefreshCategoryPrerequisiteAsync(
        MarketCategoryInstrumentCycleLease lease,
        TradingScheduleConfiguration schedule,
        CancellationToken scheduleToken,
        CancellationToken cancellationToken)
    {
        for (var retry = 0; retry <= 2; retry++)
        {
            if (!await CanContinueAsync(lease, schedule, scheduleToken, cancellationToken).ConfigureAwait(false)
                || !await cycleStore.TryBeginCategoryPrerequisiteAsync(
                    lease, clock.GetUtcNow().ToUniversalTime(), cancellationToken).ConfigureAwait(false))
            {
                return (false, null);
            }

            var request = new RefreshMarketCategoriesRequest(lease, scheduleToken);
            var response = await refreshCategoriesHandler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.Outcome is MarketCategoriesRefreshOutcome.Saved
                && await CanContinueAsync(lease, schedule, scheduleToken, cancellationToken).ConfigureAwait(false))
            {
                var completed = await cycleStore.CompleteCategoryPrerequisiteAsync(
                    lease,
                    clock.GetUtcNow().ToUniversalTime(),
                    true,
                    null,
                    cancellationToken).ConfigureAwait(false);
                return (completed, null);
            }

            if (response.Outcome is MarketCategoriesRefreshOutcome.Failed { Setup: { } setup })
            {
                // The store records the cause and releases the lease in one fenced update.
                await cycleStore.CompleteCategoryPrerequisiteAsync(
                    lease, clock.GetUtcNow().ToUniversalTime(), false, setup.ToString(), cancellationToken).ConfigureAwait(false);
                return (false, setup);
            }

            var failure = ToFailure(response.Outcome);
            await cycleStore.CompleteCategoryPrerequisiteAsync(
                lease,
                clock.GetUtcNow().ToUniversalTime(),
                false,
                ToSafeError(failure),
                cancellationToken).ConfigureAwait(false);

            if (!retryPolicy.CanRetry(
                    failure,
                    retry,
                    await IsScheduleOpenAsync(lease, scheduleToken).ConfigureAwait(false),
                    await cycleStore.HasRequestBudgetAsync(lease, cancellationToken).ConfigureAwait(false),
                    await cycleStore.TryRenewLeaseAsync(
                        lease, clock.GetUtcNow().ToUniversalTime(), LeaseDuration, cancellationToken).ConfigureAwait(false),
                    await IsAppliedEnvironmentUnchangedAsync(lease, cancellationToken).ConfigureAwait(false)))
            {
                return (false, null);
            }

            await clock.DelayAsync(retryPolicy.GetBackoff(retry), scheduleToken).ConfigureAwait(false);
        }

        return (false, null);
    }

    private async Task<CategoryOutcome> CollectCategoryAsync(
        MarketCategoryInstrumentCycleLease lease,
        long categorySnapshotRevision,
        string categoryCode,
        int updatesPerDay,
        TradingScheduleConfiguration schedule,
        CancellationToken scheduleToken,
        CancellationToken cancellationToken,
        DateTimeOffset callDeadline)
    {
        for (var retry = 0; retry <= 2; retry++)
        {
            if (!await CanContinueAsync(lease, schedule, scheduleToken, cancellationToken).ConfigureAwait(false))
            {
                return new(false, 0, null);
            }

            var admission = await cycleStore.AdmitCategoryAsync(
                lease, categoryCode, categorySnapshotRevision, clock.GetUtcNow().ToUniversalTime(), cancellationToken).ConfigureAwait(false);
            if (admission.Kind != MarketCategoryInstrumentCategoryAdmissionKind.Acquired)
            {
                return new(admission.Kind == MarketCategoryInstrumentCategoryAdmissionKind.Covered, 0, null,
                    admission.Kind == MarketCategoryInstrumentCategoryAdmissionKind.Contended);
            }

            var budgetContext = new MarketCategoryInstrumentRequestBudgetContext(
                lease.TradingDay,
                lease.ScheduledSlot,
                lease.Owner,
                lease.Fence,
                scheduleToken,
                lease.WindowEndUtc,
                lease.ScheduleRevision,
                lease.EffectiveUpdatesPerDay,
                lease.EndpointProfile,
                CategoryCode: categoryCode,
                CategorySnapshotRevision: categorySnapshotRevision,
                CategoryAttempt: admission.Attempt,
                BrokerEnvironmentId: admission.EnvironmentId,
                CallDeadlineUtc: callDeadline);
            var collectionResult = await instrumentsGateway.CollectCompleteAsync(
                lease.BrokerEnvironment,
                categoryCode,
                budgetContext,
                cancellationToken).ConfigureAwait(false);

            if (collectionResult is MarketCategoryInstrumentCollectionResult.Complete complete
                && await CanContinueAsync(lease, schedule, scheduleToken, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    var retrievedAtUtc = clock.GetUtcNow().ToUniversalTime();
                    var collectionId = Guid.NewGuid();
                    var missingOptionalValueCount = CountMissingOptionalValues(complete.Collection.Instruments);
                    await instrumentSnapshotWriter.SaveCompleteAsync(
                        complete.Collection,
                        new(
                            collectionId,
                            lease.BrokerEnvironment,
                            lease.EndpointProfile,
                            categoryCode,
                            categorySnapshotRevision,
                            lease.TradingDay,
                            lease.ScheduledSlot,
                            updatesPerDay,
                            retrievedAtUtc,
                            complete.Collection.Metadata,
                            new(
                                missingOptionalValueCount == 0
                                    ? MarketCategoryInstrumentDataQualityStatus.CompleteValidated
                                    : MarketCategoryInstrumentDataQualityStatus.CompleteValidatedWithOptionalValuesMissing,
                                complete.Collection.Instruments.Count,
                                missingOptionalValueCount),
                            lease.Owner,
                            lease.Fence,
                            lease.WindowEndUtc,
                            budgetContext),
                        scheduleToken).ConfigureAwait(false);
                    return new(true, complete.Collection.Metadata.PageNumbersFetched.Count, collectionId);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (scheduleToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Instrument category snapshot publication failed.");
                    await cycleStore.CompleteCategoryAttemptAsync(
                        lease,
                        categoryCode,
                        clock.GetUtcNow().ToUniversalTime(),
                        false,
                        "UnexpectedFailure",
                        cancellationToken).ConfigureAwait(false);
                    return new(false, 0, null);
                }
            }

            var failure = collectionResult is MarketCategoryInstrumentCollectionResult.Failed failed
                ? failed.Failure
                : new MarketCategoryInstrumentFailure(MarketCategoryInstrumentFailureCategory.ScheduleClosed, false);
            var completed = await cycleStore.CompleteCategoryAttemptAsync(
                lease,
                categoryCode,
                clock.GetUtcNow().ToUniversalTime(),
                false,
                ToSafeError(failure),
                cancellationToken).ConfigureAwait(false);
            if (!completed
                || !retryPolicy.CanRetry(
                    failure,
                    retry,
                    await IsScheduleOpenAsync(lease, scheduleToken).ConfigureAwait(false),
                    await cycleStore.HasRequestBudgetAsync(lease, cancellationToken).ConfigureAwait(false),
                    await cycleStore.TryRenewLeaseAsync(
                        lease, clock.GetUtcNow().ToUniversalTime(), LeaseDuration, cancellationToken).ConfigureAwait(false),
                    await IsAppliedEnvironmentUnchangedAsync(lease, cancellationToken).ConfigureAwait(false)))
            {
                return new(false, 0, null);
            }

            await clock.DelayAsync(retryPolicy.GetBackoff(retry), scheduleToken).ConfigureAwait(false);
        }

        return new(false, 0, null);
    }

    private async Task<bool> CanContinueAsync(
        MarketCategoryInstrumentCycleLease lease,
        TradingScheduleConfiguration schedule,
        CancellationToken scheduleToken,
        CancellationToken cancellationToken)
    {
        if (scheduleToken.IsCancellationRequested || !await IsScheduleOpenAsync(lease, scheduleToken).ConfigureAwait(false))
        {
            return false;
        }

        var nowUtc = clock.GetUtcNow().ToUniversalTime();
        return await cycleStore.TryRenewLeaseAsync(lease, nowUtc, LeaseDuration, cancellationToken).ConfigureAwait(false)
            && await IsAppliedEnvironmentUnchangedAsync(lease, cancellationToken).ConfigureAwait(false);
    }

    private Task<bool> IsScheduleOpenAsync(
        MarketCategoryInstrumentCycleLease lease,
        CancellationToken scheduleToken)
    {
        if (scheduleToken.IsCancellationRequested || clock.GetUtcNow().ToUniversalTime() >= lease.WindowEndUtc)
        {
            return Task.FromResult(false);
        }

        return scheduleGuard.IsStillActiveAsync(
            lease.BrokerEnvironment,
            new(
                lease.TradingDay,
                lease.ScheduledSlot,
                lease.Owner,
                lease.Fence,
                scheduleToken,
                lease.WindowEndUtc,
                lease.ScheduleRevision,
                lease.EffectiveUpdatesPerDay),
            scheduleToken);
    }

    private async Task<bool> IsAppliedEnvironmentUnchangedAsync(
        MarketCategoryInstrumentCycleLease lease,
        CancellationToken cancellationToken)
    {
        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        return IsSupportedAppliedEnvironment(applied, out var environment)
            && environment == lease.BrokerEnvironment
            && string.Equals(applied!.EndpointProfile, lease.EndpointProfile, StringComparison.Ordinal);
    }

    internal static bool IsSupportedAppliedEnvironment(
        AppliedBrokerEnvironmentContext? context,
        out BrokerEnvironmentKind environment) =>
        Enum.TryParse(context?.Kind, ignoreCase: true, out environment)
        && context is not null
        && context.IsExecutable
        && context.CanAccessMarketData
        && string.Equals(context.Provider, "IG", StringComparison.OrdinalIgnoreCase)
        && ((environment == BrokerEnvironmentKind.Demo && context.EndpointProfile == "IgDemo")
            || (environment == BrokerEnvironmentKind.Live && context.EndpointProfile == "IgLive"));

    private static MarketCategoryInstrumentFailure ToFailure(MarketCategoriesRefreshOutcome outcome) =>
        outcome switch
        {
            MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.Unavailable or MarketCategoriesFailureCategory.Timeout or MarketCategoriesFailureCategory.Transient } =>
                new(MarketCategoryInstrumentFailureCategory.Unavailable, true),
            MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.RateLimited } =>
                new(MarketCategoryInstrumentFailureCategory.RateLimited, true),
            MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.AllowanceExceeded } =>
                new(MarketCategoryInstrumentFailureCategory.AllowanceExceeded, false),
            MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.ScheduleClosed } =>
                new(MarketCategoryInstrumentFailureCategory.ScheduleClosed, false),
            MarketCategoriesRefreshOutcome.Failed { Category: MarketCategoriesFailureCategory.UnsupportedEnvironment } =>
                new(MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment, false),
            _ => new(MarketCategoryInstrumentFailureCategory.CategoryPrerequisiteFailed, false)
        };

    private static string ToSafeError(MarketCategoryInstrumentFailure failure) => failure.Category switch
    {
        MarketCategoryInstrumentFailureCategory.Unavailable or MarketCategoryInstrumentFailureCategory.Timeout
            or MarketCategoryInstrumentFailureCategory.RateLimited =>
            "ProviderUnavailable",
        MarketCategoryInstrumentFailureCategory.InvalidCollection or MarketCategoryInstrumentFailureCategory.IncompleteCollection =>
            "InvalidResponse",
        MarketCategoryInstrumentFailureCategory.AllowanceUnavailable or MarketCategoryInstrumentFailureCategory.AllowanceZero
            or MarketCategoryInstrumentFailureCategory.AllowanceExceeded
            or MarketCategoryInstrumentFailureCategory.AllowanceTooSmall =>
            "BudgetExhausted",
        MarketCategoryInstrumentFailureCategory.ScheduleClosed =>
            "WindowClosed",
        MarketCategoryInstrumentFailureCategory.LeaseLost or MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment =>
            "Conflict",
        _ => "UnexpectedFailure"
    };

    internal static int CountMissingOptionalValues(IReadOnlyList<MarketCategoryInstrument> instruments) =>
        instruments.Sum(item =>
            (item.InstrumentType is null ? 1 : 0)
            + (item.UnderlyingName is null ? 1 : 0)
            + (item.Expiry is null ? 1 : 0)
            + (item.LotSize is null ? 1 : 0)
            + (item.OtcTradeable is null ? 1 : 0)
            + (item.ScalingFactor is null ? 1 : 0)
            + (item.ExpiryTimestamp is null ? 1 : 0)
            + (item.MarketStatus is null ? 1 : 0)
            + (item.DelayTime is null ? 1 : 0)
            + (item.Bid is null ? 1 : 0)
            + (item.Offer is null ? 1 : 0)
            + (item.High is null ? 1 : 0)
            + (item.Low is null ? 1 : 0)
            + (item.NetChange is null ? 1 : 0)
            + (item.PercentageChange is null ? 1 : 0)
            + (item.UpdateTime is null ? 1 : 0)
            + (item.Popularity is null ? 1 : 0));

    private static DateOnly GetTradingDayOrToday(TradingScheduleConfiguration schedule, DateTimeOffset nowUtc)
    {
        if (TradingScheduleGate.TryResolveTimeZone(schedule.TimeZone, out var zone))
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime);
        }

        return DateOnly.FromDateTime(nowUtc.UtcDateTime);
    }

    private MarketCategoryInstrumentCycleResult Poll(string status, DateTimeOffset nowUtc, int completed, int failed) =>
        new(status, nowUtc.Add(ConfigurationRecheckInterval), completed, failed);

    private MarketCategoryInstrumentCycleResult WaitForSetup(MarketCategoryPrerequisiteSetup setup, DateTimeOffset nextBoundary)
    {
        var recheck = clock.GetUtcNow().ToUniversalTime().Add(ConfigurationRecheckInterval);
        return new($"WaitingForSetup:{setup}", recheck < nextBoundary ? recheck : nextBoundary, 0, 0);
    }

    private sealed record CategoryOutcome(bool Succeeded, int ProviderPages, Guid? CollectionId, bool Contended = false);
}
