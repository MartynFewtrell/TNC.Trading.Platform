using System.Data;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;
using TNC.Trading.Platform.Infrastructure.Configuration.SqlServer;
using TNC.Trading.Platform.Infrastructure.Integrations.Ig;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.IntegrationTests;

[Collection("SQL Server")]
public sealed class MarketCategoryInstrumentRequestSqlIntegrationTests(SqlServerDatabaseFixture fixture)
{
    private const string Code = "CAT";
    private static readonly DateTimeOffset Start = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);
    private CancellationToken Token => fixture.CancellationToken;

    /// <summary>WI1: upgrading the immediately prior schema marks existing successes scheduled without changing snapshot versions or observations.</summary>
    [Fact]
    public async Task MigrateAsync_ShouldPreserveRunAndObservation_WhenUpgradingPriorSchema()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.GetService<IMigrator>().MigrateAsync("20260925090956_AllowEmptyMarketCategoryInstrumentCollections", Token);
        var id = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, Token);
        var runId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MarketCategoryInstrumentCollectionRuns
                (CollectionId, BrokerEnvironmentId, EndpointProfile, CategoryCode, CategorySnapshotRevision,
                 SnapshotVersion, TradingDay, ScheduledSlot, EffectiveUpdatesPerDay, RetrievedAtUtc, PageSize, PageCount,
                 ProviderTotalPages, ProviderTotalResults, ResultCount, QualityStatus, MissingOptionalValueCount, IsComplete)
            VALUES ({runId}, {id}, N'IgDemo', {Code}, 1, 7, CONVERT(date, {Start}), 0, 1, {Start}, 100, 1, 1, 1, 1, N'Complete', 0, 1);
            INSERT INTO MarketCategoryInstrumentObservations
                (CollectionId, Epic, BrokerEnvironmentId, CategoryCode, RetrievedAtUtc, InstrumentName)
            VALUES ({runId}, N'EPIC-A', {id}, {Code}, {Start}, N'Test instrument');
            """, Token);

        await context.Database.MigrateAsync(Token);

        var run = await context.MarketCategoryInstrumentCollectionRuns.Include(item => item.Observations).SingleAsync(Token);
        Assert.Equal(runId, run.CollectionId);
        Assert.Equal("Scheduled", run.TriggerSource);
        Assert.Null(run.CollectionRequestId);
        Assert.Equal(7, run.SnapshotVersion);
        Assert.Equal("EPIC-A", Assert.Single(run.Observations).Epic);
        Assert.Empty(await context.MarketCategoryInstrumentCollectionRequests.ToListAsync(Token));
    }

    /// <summary>WI1: independent SQL contexts converge on one request and one owner, and an expired owner cannot update after restart/reclaim.</summary>
    [Fact]
    public async Task ClaimAsync_ShouldFenceExpiredOwner_WhenIndependentContextsContendAndRestart()
    {
        await fixture.ResetDatabaseAsync();
        await using var first = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(first);
        await using var second = fixture.CreateDbContext();
        var clock = new TestClock();
        var resolver = new TestResolver(id);
        var one = new EfMarketCategoryInstrumentCollectionRequestStore(first, resolver, clock);
        var two = new EfMarketCategoryInstrumentCollectionRequestStore(second, resolver, clock);
        var previews = await Task.WhenAll(
            one.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator-a", Token),
            two.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator-b", Token));
        Assert.NotNull(previews[0]);
        Assert.Equal(previews[0], previews[1]);
        Assert.Equal(1, await first.MarketCategoryInstrumentCollectionRequests.CountAsync(Token));

        var duration = TimeSpan.FromMinutes(1);
        var claims = await Task.WhenAll(
            one.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), duration, Token),
            two.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), duration, Token));
        var firstClaim = Assert.Single(claims.OfType<MarketCategoryInstrumentRequestClaim>());
        Assert.True(await one.RecordPageCountAsync(firstClaim, 3, Token));
        clock.UtcNow += duration / 2;
        var renewed = await two.RenewAsync(firstClaim, duration, Token);
        Assert.NotNull(renewed);
        Assert.True(renewed.ExpiresAtUtc > firstClaim.ExpiresAtUtc);
        clock.UtcNow = renewed.ExpiresAtUtc;
        Assert.False(await one.RecordPageCountAsync(firstClaim, 5, Token));

        await using var restarted = fixture.CreateDbContext();
        var replacement = await new EfMarketCategoryInstrumentCollectionRequestStore(restarted, resolver, clock)
            .ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), duration, Token);
        Assert.NotNull(replacement);
        Assert.Equal(firstClaim.RequestId, replacement.RequestId);
        Assert.True(replacement.Fence > firstClaim.Fence);
        Assert.Equal(2, replacement.AttemptCount);
        Assert.Equal(3, replacement.DiscoveredPageCount);
        Assert.Null(await one.RenewAsync(firstClaim, duration, Token));
        Assert.False(await one.ReleaseAsync(firstClaim, MarketCategoryInstrumentRequestState.Failed, clock.UtcNow, "Timeout", Token,
            recordTransientFailure: true));
        Assert.Equal(0, await restarted.MarketCategoryInstrumentCollectionRequests.Select(item => item.TransientFailureCount).SingleAsync(Token));
    }

    /// <summary>WI1: revision and applied identity guard both writes; repeated saves and deselection do not enqueue or cancel one-off work.</summary>
    [Fact]
    public async Task SaveAsync_ShouldAtomicallyQueueOnlyNewInterest_WhenRevisionAndEnvironmentMatch()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        var demoId = await MigrateAndSetupAsync(context);
        var liveId = Guid.NewGuid();
        context.BrokerEnvironments.Add(new BrokerEnvironmentEntity
        {
            BrokerEnvironmentId = liveId, Name = "Fixture Live", NormalizedName = "FIXTURE LIVE",
            Provider = "IG", Kind = "Live", Lifecycle = "Active", Availability = "Available", EndpointProfile = "IgLive"
        });
        context.MarketCategories.Add(new MarketCategoryEntity { BrokerEnvironmentId = liveId, Code = Code });
        context.MarketCategoryInterestStates.AddRange(
            new MarketCategoryInterestStateEntity { BrokerEnvironmentId = demoId, Revision = 2 },
            new MarketCategoryInterestStateEntity { BrokerEnvironmentId = liveId, Revision = 2 });
        var selection = await context.BrokerEnvironmentSelections.SingleAsync(Token);
        selection.AppliedBrokerEnvironmentId = liveId;
        await context.SaveChangesAsync(Token);
        var writer = new EfMarketCategoryInstrumentInterestStore(context, new SqlAppliedBrokerEnvironmentContextResolver(context));

        await Assert.ThrowsAsync<MarketCategoryInstrumentEnvironmentChangedException>(() =>
            writer.SaveAsync(BrokerEnvironmentKind.Live, [new(Code, true)], 2, Token, demoId));
        await Assert.ThrowsAsync<MarketCategoryInstrumentInterestConflictException>(() =>
            writer.SaveAsync(BrokerEnvironmentKind.Live, [new(Code, true)], 1, Token, liveId));
        Assert.Equal(2, await context.MarketCategoryInterestStates.CountAsync(item => item.Revision == 2, Token));
        Assert.Empty(await context.MarketCategoryInterests.ToListAsync(Token));
        Assert.Empty(await context.MarketCategoryInstrumentCollectionRequests.ToListAsync(Token));
        Assert.Equal(3, await writer.SaveAsync(BrokerEnvironmentKind.Live, [new(Code, true)], 2, Token, liveId, "operator"));
        Assert.Equal(4, await writer.SaveAsync(BrokerEnvironmentKind.Live, [new(Code, true)], 3, Token, liveId));
        Assert.Equal(5, await writer.SaveAsync(BrokerEnvironmentKind.Live, [new(Code, false)], 4, Token, liveId));

        selection.AppliedBrokerEnvironmentId = demoId;
        await context.SaveChangesAsync(Token);
        Assert.Equal(3, await writer.SaveAsync(BrokerEnvironmentKind.Demo, [new(Code, true)], 2, Token, demoId));
        var requests = await context.MarketCategoryInstrumentCollectionRequests.AsNoTracking().ToListAsync(Token);
        Assert.Equal(2, requests.Count);
        Assert.Equal("operator", Assert.Single(requests, item => item.BrokerEnvironmentId == liveId).RequestedBy);
        Assert.Equal(MarketCategoryInstrumentRequestSource.Interest, Assert.Single(requests, item => item.BrokerEnvironmentId == demoId).Source);
        Assert.All(requests, item => Assert.Equal(MarketCategoryInstrumentRequestState.Queued, item.State));
        Assert.Empty(await context.InstrumentCollectionCycleStates.ToListAsync(Token));
    }

    /// <summary>WI1: if the context changes after the save begins, the Interest revision, selections and queue insertion all roll back.</summary>
    [Fact]
    public async Task SaveAsync_ShouldRollBackBothWrites_WhenFinalEnvironmentCheckFails()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(context);
        var writer = new EfMarketCategoryInstrumentInterestStore(context, new TestResolver(id, changeAfterFirstRead: true));

        await Assert.ThrowsAsync<MarketCategoryInstrumentEnvironmentChangedException>(() =>
            writer.SaveAsync(BrokerEnvironmentKind.Demo, [new(Code, true)], 0, Token, id));

        await using var fresh = fixture.CreateDbContext();
        Assert.Empty(await fresh.MarketCategoryInterestStates.ToListAsync(Token));
        Assert.Empty(await fresh.MarketCategoryInterests.ToListAsync(Token));
        Assert.Empty(await fresh.MarketCategoryInstrumentCollectionRequests.ToListAsync(Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestCollectionAsync_ShouldRollBack_WhenAppliedContextChangesDuringTheProtectedWrite(bool retry)
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(context);
        var clock = new TestClock();
        long? failedId = null;
        if (retry)
        {
            var seed = new EfMarketCategoryInstrumentCollectionRequestStore(context, new TestResolver(id), clock);
            await seed.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
            var claim = await seed.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
            Assert.NotNull(claim);
            Assert.True(await seed.ReleaseAsync(claim, MarketCategoryInstrumentRequestState.Failed, clock.UtcNow, "Timeout", Token));
            failedId = claim.RequestId;
        }

        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(context, new TestResolver(id, changeAfterFirstRead: true), clock);
        await Assert.ThrowsAsync<MarketCategoryInstrumentEnvironmentChangedException>(() =>
            queue.RequestCollectionAsync(id, BrokerEnvironmentKind.Demo, Code, failedId, "operator", Token));

        await using var fresh = fixture.CreateDbContext();
        var requests = await fresh.MarketCategoryInstrumentCollectionRequests.AsNoTracking().ToListAsync(Token);
        if (retry)
        {
            var failed = Assert.Single(requests);
            Assert.Equal(failedId, failed.RequestId);
            Assert.Equal(MarketCategoryInstrumentRequestState.Failed, failed.State);
        }
        else
        {
            Assert.Empty(requests);
        }

        Assert.Empty(await fresh.InstrumentCollectionCycleStates.ToListAsync(Token));
    }

    /// <summary>WI1: legacy selected categories reconcile once; repeat preview/reconcile preserves failure; only eligible explicit retry creates new work, which removal retires.</summary>
    [Fact]
    public async Task ReconcileAsync_ShouldRespectExistingOutcomeAndQueueAgain_WhenSelectedCategoryReturns()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(context);
        context.MarketCategoryInterests.Add(new MarketCategoryInterestEntity { BrokerEnvironmentId = id, CategoryCode = Code, SelectedAtUtc = Start });
        await context.SaveChangesAsync(Token);
        var resolver = new TestResolver(id);
        var clock = new TestClock();
        var store = new EfMarketCategoryInstrumentCollectionRequestStore(context, resolver, clock);
        var catalogue = new EfMarketCategorySnapshotStore(context, resolver, clock);
        Assert.Equal(1, await store.ReconcileAsync(id, BrokerEnvironmentKind.Demo, Token));
        var claim = await store.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(claim);
        var eligible = Start.AddMinutes(2);
        Assert.True(await store.ReleaseAsync(claim, MarketCategoryInstrumentRequestState.Failed, eligible, "InvalidData", Token));
        Assert.Equal(0, await store.ReconcileAsync(id, BrokerEnvironmentKind.Demo, Token));
        var failed = await store.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        Assert.NotNull(failed);
        Assert.Equal(MarketCategoryInstrumentRequestState.Failed, failed.State);
        Assert.Equal(failed, await store.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, failed.RequestId, "operator", Token));

        clock.UtcNow = eligible;
        var retry = await store.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, failed.RequestId, "operator", Token);
        Assert.NotNull(retry);
        Assert.NotEqual(failed.RequestId, retry.RequestId);
        Assert.Equal(retry, await store.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, failed.RequestId, "operator", Token));
        var running = await store.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(running);

        await catalogue.ReplaceAsync(new([], clock.UtcNow), Token);
        Assert.Null(await store.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token));
        Assert.False(await store.RecordPageCountAsync(running, 2, Token));
        Assert.Equal(0, await store.ReconcileAsync(id, BrokerEnvironmentKind.Demo, Token));
        await catalogue.ReplaceAsync(new([new(Code, false)], clock.UtcNow), Token);
        Assert.Equal(1, await store.ReconcileAsync(id, BrokerEnvironmentKind.Demo, Token));
        Assert.Equal(new[] { MarketCategoryInstrumentRequestState.Failed, MarketCategoryInstrumentRequestState.Removed, MarketCategoryInstrumentRequestState.Queued },
            await context.MarketCategoryInstrumentCollectionRequests.OrderBy(item => item.RequestId).Select(item => item.State).ToArrayAsync(Token));
    }

    /// <summary>WI1: scheduled and on-demand successes can share a slot, but a second success for one request is rejected and an old fence cannot mark completion.</summary>
    [Fact]
    public async Task CompleteWithinPublicationAsync_ShouldRequireCurrentFence_WhenRecordingAnOnDemandRunInAnOccupiedSlot()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(context);
        var clock = new TestClock();
        var store = new EfMarketCategoryInstrumentCollectionRequestStore(context, new TestResolver(id), clock);
        await store.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var duration = TimeSpan.FromMinutes(1);
        var stale = await store.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), duration, Token);
        Assert.NotNull(stale);
        clock.UtcNow = stale.ExpiresAtUtc;
        var current = await store.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), duration, Token);
        Assert.NotNull(current);

        var scheduled = CompleteRun(id, null, 1);
        var onDemand = CompleteRun(id, current.RequestId, 2);
        await using (var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, Token))
        {
            await MarketCategoryInstrumentSqlLock.AcquireAsync(context, $"MarketCategoryInstruments/{id:N}", "Exclusive", Token);
            context.MarketCategoryInstrumentCollectionRuns.AddRange(scheduled, onDemand);
            context.MarketCategoryInstrumentCatalogStates.Add(new MarketCategoryInstrumentCatalogStateEntity
            {
                BrokerEnvironmentId = id, CategoryCode = Code, CollectionId = onDemand.CollectionId,
                SnapshotVersion = onDemand.SnapshotVersion, LastRefreshedAtUtc = clock.UtcNow
            });
            await context.SaveChangesAsync(Token);
            Assert.Equal(0, await EfMarketCategoryInstrumentCollectionRequestStore.CompleteWithinPublicationAsync(
                context, stale, onDemand.CollectionId, clock.UtcNow, Token));
            Assert.Equal(1, await EfMarketCategoryInstrumentCollectionRequestStore.CompleteWithinPublicationAsync(
                context, current, onDemand.CollectionId, clock.UtcNow, Token));
            await transaction.CommitAsync(Token);
        }

        var request = await context.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
        Assert.Equal(MarketCategoryInstrumentRequestState.Succeeded, request.State);
        Assert.Equal(onDemand.CollectionId, request.ResultCollectionId);
        Assert.Equal(2, await context.MarketCategoryInstrumentCollectionRuns.CountAsync(Token));
        context.MarketCategoryInstrumentCollectionRuns.Add(CompleteRun(id, current.RequestId, 3));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task OnDemandWinner_CrossesSlotAndCoversDeferredScheduledAttempt()
    {
        await fixture.ResetDatabaseAsync();
        await using var requestDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(requestDb);
        await SetCapacityAsync(requestDb, id);
        await using var scheduledDb = fixture.CreateDbContext();
        var clock = new TestClock();
        var resolver = new TestResolver(id);
        var schedule = new TestSchedule();
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(requestDb, resolver, clock);
        var cycles = new EfMarketCategoryInstrumentCycleStore(scheduledDb, resolver, clock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(new(requestDb, resolver, clock), clock, schedule);
        var publisher = new EfMarketCategoryInstrumentSnapshotStore(requestDb, resolver, clock, schedule);
        await queue.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var claim = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(claim);
        var admission = OnDemandAdmission(claim);
        Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
        schedule.Slot = 1;
        clock.UtcNow = Start.AddSeconds(30);
        var scheduled = await AcquireScheduledAsync(cycles, clock, 1);
        Assert.Equal(MarketCategoryInstrumentCategoryAdmissionKind.Contended,
            (await cycles.AdmitCategoryAsync(scheduled, Code, 1, clock.UtcNow, Token)).Kind);
        Assert.Empty(await scheduledDb.InstrumentCollectionCategoryAttempts.ToListAsync(Token));
        Assert.True(await cycles.CompleteCycleAsync(scheduled, clock.UtcNow, "Pending", Token));

        Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
        var provenance = EmptyProvenance(admission);
        var snapshot = await publisher.SaveCompleteAsync(EmptyCollection(), provenance, Token);
        Assert.Equal(1, snapshot.Provenance.ScheduledSlot);
        var run = await requestDb.MarketCategoryInstrumentCollectionRuns.AsNoTracking().SingleAsync(Token);
        Assert.Equal("OnDemand", run.TriggerSource);
        Assert.Equal(1, run.ScheduledSlot);
        Assert.Equal(claim.RequestId, run.CollectionRequestId);
        var request = await requestDb.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
        Assert.Equal(MarketCategoryInstrumentRequestState.Succeeded, request.State);
        Assert.Equal(run.CollectionId, request.ResultCollectionId);

        var resumed = scheduled with { Owner = Guid.NewGuid() };
        var resumedFence = await cycles.TryAcquireLeaseAsync(resumed, clock.UtcNow,
            TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(resumedFence);
        resumed = resumed with { Fence = resumedFence.Value };
        Assert.True(await cycles.HasCompletedPrerequisiteAsync(resumed, Token));
        Assert.Equal(MarketCategoryInstrumentCategoryAdmissionKind.Covered,
            (await cycles.AdmitCategoryAsync(resumed, Code, 1, clock.UtcNow, Token)).Kind);
        Assert.Empty(await scheduledDb.InstrumentCollectionCategoryAttempts.ToListAsync(Token));
        Assert.Equal(2, await requestDb.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
        Assert.False(await budget.IsExecutionContextStillActiveAsync(BrokerEnvironmentKind.Demo, admission, Token));
    }

    [Theory]
    [InlineData("empty", 0, "Succeeded", null)]
    [InlineData("one", 0, "Succeeded", null)]
    [InlineData("cutoff", 0, "Failed", "FullWindowExceeded")]
    [InlineData("cutoff", 10, "WaitingForWindow", "WindowClosed")]
    [InlineData("closed", -10, "WaitingForWindow", "WindowClosed")]
    [InlineData("zero", 0, "WaitingForAllowance", "AllowanceZero")]
    [InlineData("unset", 0, "WaitingForAllowance", "AllowanceUnavailable")]
    [InlineData("tooSmall", 0, "Failed", "AllowanceTooSmall")]
    [InlineData("exhausted", 0, "WaitingForAllowance", "AllowanceExceeded")]
    public async Task ProcessNextAsync_ShouldPersistConfirmedOutcomeInFreshScope(
        string scenario, int startOffsetSeconds, string expectedState, string? expectedReason)
    {
        await fixture.ResetDatabaseAsync();
        await using var producerDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(producerDb);
        await SetCapacityAsync(producerDb, id, scenario switch
        {
            "unset" => null,
            "zero" => 0,
            "tooSmall" => 1,
            _ => 10
        });
        var clock = new TestClock { UtcNow = Start.AddSeconds(startOffsetSeconds) };
        var resolver = new TestResolver(id);
        await new EfMarketCategoryInstrumentCollectionRequestStore(producerDb, resolver, clock)
            .EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        if (scenario == "exhausted")
        {
            Assert.True(await new EfMarketCategoryInstrumentCycleStore(producerDb, resolver, clock)
                .TryConsumeManualRequestBudgetAsync(BrokerEnvironmentKind.Demo, DateOnly.FromDateTime(Start.UtcDateTime),
                    0, 1, Start, Start.AddMinutes(1), 10, Token));
        }

        await using var workerDb = fixture.CreateDbContext();
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(workerDb, resolver, clock);
        var applicationClock = new TimeProviderMarketCategoryInstrumentClock(clock);
        var configuration = new PlatformConfigurationService(new ProcessorConfiguration());
        var policy = new MarketCategoryInstrumentSchedulePolicy(new TradingScheduleGate(), applicationClock);
        var frequency = new ProcessorFrequency();
        var guard = new MarketCategoryInstrumentScheduleGuard(configuration, resolver, frequency, policy, applicationClock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(new(workerDb, resolver, clock), clock, guard, queue);
        var gatewayCalls = 0;
        var gateway = new ProcessorGateway(async (admission, token) =>
        {
            gatewayCalls++;
            if (await budget.CheckFitAsync(BrokerEnvironmentKind.Demo, admission, 2, 2, token) is { } denial)
            {
                return new MarketCategoryInstrumentCollectionResult.Failed(new(denial, false));
            }
            Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, token));
            if (scenario == "cutoff")
            {
                clock.UtcNow = Start.AddMinutes(1);
                return new MarketCategoryInstrumentCollectionResult.Failed(new(MarketCategoryInstrumentFailureCategory.ScheduleClosed, false));
            }

            clock.UtcNow = Start.AddSeconds(31);
            Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, token));
            Assert.True(await budget.RecordDiscoveredPageCountAsync(admission, 1, token));
            if (scenario == "empty")
            {
                return new MarketCategoryInstrumentCollectionResult.Complete(EmptyCollection());
            }

            return new MarketCategoryInstrumentCollectionResult.Complete(new(
                BrokerEnvironmentKind.Demo, Code, new(150, [0], 1, 1),
                [new("EPIC", "Instrument", null, null, null, null, null, null, null, null,
                    null, null, null, null, null, null, null, null, null)]));
        });
        var processor = new MarketCategoryInstrumentRequestProcessor(configuration, resolver, frequency, queue,
            policy, budget, gateway, new EfMarketCategoryInstrumentSnapshotStore(workerDb, resolver, clock, guard),
            new MarketCategoryInstrumentRetryPolicy(), applicationClock);
        await processor.ProcessNextAsync(Token);

        await using var observer = fixture.CreateDbContext();
        var request = await observer.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
        Assert.Equal(expectedState, request.State.ToString());
        Assert.Equal(expectedReason, request.SafeReason);
        Assert.Equal(scenario == "closed" ? 0 : 1, gatewayCalls);
        if (expectedState == "Succeeded")
        {
            var run = await observer.MarketCategoryInstrumentCollectionRuns.AsNoTracking().SingleAsync(Token);
            Assert.Equal(1, run.ScheduledSlot);
            Assert.Equal(run.CollectionId, request.ResultCollectionId);
            Assert.Equal(1, request.DiscoveredPageCount);
            Assert.Equal(scenario == "one" ? 1 : 0, await observer.MarketCategoryInstrumentObservations.CountAsync(Token));
        }
        else
        {
            Assert.Empty(await observer.MarketCategoryInstrumentCollectionRuns.ToListAsync(Token));
            if (expectedState == "WaitingForWindow")
            {
                Assert.Equal(scenario == "closed" ? Start : Start.AddDays(3), request.EligibleAtUtc);
            }
            if (expectedState == "WaitingForAllowance")
            {
                Assert.Equal(scenario == "exhausted" ? Start.AddDays(3) : Start.AddSeconds(30), request.EligibleAtUtc);
            }
            if (scenario != "cutoff")
            {
                Assert.Equal(scenario == "exhausted" ? 10 : 0,
                    await observer.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
            }
        }
    }

    [Fact]
    public async Task ProcessNextAsync_WaitsAndExpiredClaimsDoNotConsumeDurableTransientRetries()
    {
        await fixture.ResetDatabaseAsync();
        await using var producerDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(producerDb);
        await SetCapacityAsync(producerDb, id, 0);
        var clock = new TestClock { UtcNow = Start.AddSeconds(-10) };
        var resolver = new TestResolver(id);
        var producer = new EfMarketCategoryInstrumentCollectionRequestStore(producerDb, resolver, clock);
        await producer.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);

        var appClock = new TimeProviderMarketCategoryInstrumentClock(clock);
        var configuration = new PlatformConfigurationService(new ProcessorConfiguration());
        var frequency = new ProcessorFrequency();
        var policy = new MarketCategoryInstrumentSchedulePolicy(new TradingScheduleGate(), appClock);
        var guard = new MarketCategoryInstrumentScheduleGuard(configuration, resolver, frequency, policy, appClock);

        async Task TickAndAssertAsync(MarketCategoryInstrumentRequestState state, string reason, int attempts, int failures, int delay)
        {
            await using var workerDb = fixture.CreateDbContext();
            var queue = new EfMarketCategoryInstrumentCollectionRequestStore(workerDb, resolver, clock);
            var budget = new EfMarketCategoryInstrumentRequestBudget(new(workerDb, resolver, clock), clock, guard, queue);
            var gateway = new ProcessorGateway(async (admission, token) =>
            {
                if (await budget.CheckFitAsync(BrokerEnvironmentKind.Demo, admission, 2, 2, token) is { } denial)
                {
                    return new MarketCategoryInstrumentCollectionResult.Failed(new(denial, false));
                }

                Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, token));
                return new MarketCategoryInstrumentCollectionResult.Failed(new(MarketCategoryInstrumentFailureCategory.Timeout, true));
            });
            var processor = new MarketCategoryInstrumentRequestProcessor(configuration, resolver, frequency, queue,
                policy, budget, gateway, new EfMarketCategoryInstrumentSnapshotStore(workerDb, resolver, clock, guard),
                new MarketCategoryInstrumentRetryPolicy(), appClock);
            await processor.ProcessNextAsync(Token);

            var saved = await producerDb.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
            Assert.Equal(state, saved.State);
            Assert.Equal(reason, saved.SafeReason);
            Assert.Equal(attempts, saved.AttemptCount);
            Assert.Equal(failures, saved.TransientFailureCount);
            Assert.Equal(clock.UtcNow.AddSeconds(delay), saved.EligibleAtUtc);
            clock.UtcNow = saved.EligibleAtUtc;
        }

        await TickAndAssertAsync(MarketCategoryInstrumentRequestState.WaitingForWindow, "WindowClosed", 1, 0, 10);
        await TickAndAssertAsync(MarketCategoryInstrumentRequestState.WaitingForAllowance, "AllowanceZero", 2, 0, 30);
        var abandoned = await producer.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromSeconds(1), Token);
        Assert.NotNull(abandoned);
        clock.UtcNow = abandoned.ExpiresAtUtc;
        await SetCapacityAsync(producerDb, id);

        await TickAndAssertAsync(MarketCategoryInstrumentRequestState.Queued, "Timeout", 4, 1, 2);
        await TickAndAssertAsync(MarketCategoryInstrumentRequestState.Queued, "Timeout", 5, 2, 5);
        await TickAndAssertAsync(MarketCategoryInstrumentRequestState.Failed, "Timeout", 6, 3, 0);
        Assert.Equal(3, await producerDb.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));

        var retry = await producer.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, abandoned.RequestId, "operator", Token);
        Assert.NotNull(retry);
        Assert.NotEqual(abandoned.RequestId, retry.RequestId);
        var freshClaim = await producer.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(freshClaim);
        Assert.Equal(retry.RequestId, freshClaim.RequestId);
        Assert.Equal(1, freshClaim.AttemptCount);
        Assert.Equal(0, freshClaim.TransientFailureCount);
    }

    [Fact]
    public async Task RetryAsync_ShouldNotQueueOversizedRequestUntilStoredEstimateFitsFullCapacity()
    {
        await fixture.ResetDatabaseAsync();
        await using var db = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(db);
        await SetCapacityAsync(db, id);
        var clock = new TestClock();
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(db, new TestResolver(id), clock);
        await queue.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var claim = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(2), Token);
        Assert.NotNull(claim);
        Assert.True(await queue.RecordPageCountAsync(claim, 10, Token));
        Assert.True(await queue.ReleaseAsync(claim, MarketCategoryInstrumentRequestState.Failed, Start, "AllowanceTooSmall", Token));

        var denied = await queue.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, claim.RequestId, "operator", Token);
        Assert.Equal(claim.RequestId, denied?.RequestId);
        var settings = await db.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == id, Token);
        settings.ApprovedNonTradingDailyRequestAllowance = 11;
        await db.SaveChangesAsync(Token);

        var retried = await queue.RetryAsync(id, BrokerEnvironmentKind.Demo, Code, claim.RequestId, "operator", Token);
        Assert.NotNull(retried);
        Assert.NotEqual(claim.RequestId, retried.RequestId);
        var next = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(2), Token);
        Assert.Equal(10, next?.DiscoveredPageCount);
        Assert.Empty(await db.InstrumentCollectionCycleStates.ToListAsync(Token));
    }

    [Fact]
    public async Task ExpiredOnDemandClaim_AllowsScheduledTakeoverWhileCallInFlightAndCannotChargeOrPublishAgain()
    {
        await fixture.ResetDatabaseAsync();
        await using var requestDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(requestDb);
        await SetCapacityAsync(requestDb, id);
        await using var scheduledDb = fixture.CreateDbContext();
        var clock = new TestClock();
        var resolver = new TestResolver(id);
        var schedule = new TestSchedule();
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(requestDb, resolver, clock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(new(requestDb, resolver, clock), clock, schedule);
        var cycles = new EfMarketCategoryInstrumentCycleStore(scheduledDb, resolver, clock);
        var publisher = new EfMarketCategoryInstrumentSnapshotStore(requestDb, resolver, clock, schedule);
        await queue.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var claim = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(claim);
        var admission = OnDemandAdmission(claim);
        var handler = new HeldProviderCall();
        using var client = new HttpClient(handler);
        var gateway = new IgMarketCategoryInstrumentsGateway(client, new TestCredentials(), resolver,
            budget, new IgProviderRequestThrottle(TimeSpan.Zero), timeProvider: clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var oldCollection = gateway.CollectCompleteAsync(BrokerEnvironmentKind.Demo, Code, admission, timeout.Token);
        try
        {
            await handler.Started.Task.WaitAsync(timeout.Token);
            // Admission renewed the lease before entering HTTP. Read the persisted expiry from
            // the independent scope, not the original claim with its pre-admission expiry.
            var renewedExpiry = await scheduledDb.MarketCategoryInstrumentCollectionRequests
                .Select(item => item.LeaseExpiresAtUtc).SingleAsync(timeout.Token);
            Assert.NotNull(renewedExpiry);
            clock.UtcNow = renewedExpiry.Value;

            var scheduled = await AcquireScheduledAsync(cycles, clock, 0);
            Assert.Equal(MarketCategoryInstrumentCategoryAdmissionKind.Acquired,
                (await cycles.AdmitCategoryAsync(scheduled, Code, 1, clock.UtcNow, timeout.Token)).Kind);
            Assert.False(oldCollection.IsCompleted);
            Assert.False(handler.Finish.Task.IsCompleted);
        }
        finally
        {
            handler.Finish.TrySetResult();
            await oldCollection;
        }
        var failed = Assert.IsType<MarketCategoryInstrumentCollectionResult.Failed>(await oldCollection);
        Assert.Equal(MarketCategoryInstrumentFailureCategory.LeaseLost, failed.Failure.Category);
        Assert.Equal(1, handler.Calls);
        Assert.Null(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.SaveCompleteAsync(EmptyCollection(), EmptyProvenance(admission), Token));
        Assert.Empty(await requestDb.MarketCategoryInstrumentCollectionRuns.ToListAsync(Token));
        Assert.Equal(1, await requestDb.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
    }

    [Theory]
    [InlineData("publish")]
    [InlineData("failure")]
    [InlineData("expiry")]
    public async Task ScheduledWinner_OnlyConfirmedPublicationCoversWaitingRequest(string resolution)
    {
        await fixture.ResetDatabaseAsync();
        await using var scheduledDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(scheduledDb);
        await SetCapacityAsync(scheduledDb, id);
        await using var requestDb = fixture.CreateDbContext();
        var clock = new TestClock();
        var resolver = new TestResolver(id);
        var schedule = new TestSchedule();
        var cycles = new EfMarketCategoryInstrumentCycleStore(scheduledDb, resolver, clock);
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(requestDb, resolver, clock);
        var publisher = new EfMarketCategoryInstrumentSnapshotStore(scheduledDb, resolver, clock, schedule);
        var budget = new EfMarketCategoryInstrumentRequestBudget(cycles, clock, schedule);
        var scheduled = await AcquireScheduledAsync(cycles, clock, 0);
        await queue.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var attempt = await cycles.AdmitCategoryAsync(scheduled, Code, 1, Start, Token);
        Assert.Equal(MarketCategoryInstrumentCategoryAdmissionKind.Acquired, attempt.Kind);
        var admission = new MarketCategoryInstrumentRequestBudgetContext(scheduled.TradingDay, 0, scheduled.Owner, scheduled.Fence,
            ScheduleWindowEndUtc: scheduled.WindowEndUtc, ScheduleRevision: scheduled.ScheduleRevision,
            EffectiveUpdatesPerDay: 2, AppliedEndpointProfile: "IgDemo", CategoryCode: Code, CategorySnapshotRevision: 1,
            CategoryAttempt: attempt.Attempt, BrokerEnvironmentId: id);
        Assert.Null(await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token));
        var deadline = await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token);
        Assert.NotNull(deadline);
        var provenance = EmptyProvenance(admission);
        if (resolution == "publish")
        {
            await publisher.SaveCompleteAsync(EmptyCollection(), provenance, Token);
            var covered = await requestDb.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
            Assert.Equal(MarketCategoryInstrumentRequestState.Succeeded, covered.State);
            Assert.Equal(provenance.RunId, covered.ResultCollectionId);
            Assert.Null(await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token));
        }
        else
        {
            if (resolution == "expiry")
            {
                clock.UtcNow = deadline.Value;
            }
            else
            {
                Assert.True(await cycles.CompleteCategoryAttemptAsync(scheduled, Code, clock.UtcNow, false, "ProviderUnavailable", Token));
            }
            Assert.NotNull(await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token));
            Assert.False(await budget.IsExecutionContextStillActiveAsync(BrokerEnvironmentKind.Demo, admission, Token));
            Assert.Null(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.SaveCompleteAsync(EmptyCollection(), provenance, Token));
            Assert.Empty(await scheduledDb.MarketCategoryInstrumentCollectionRuns.ToListAsync(Token));
        }

        Assert.Equal(1, await requestDb.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
    }

    [Fact]
    public async Task CatalogueRevisionChange_RejectsOldAdmissionAndPublicationButAllowsRequeue()
    {
        await fixture.ResetDatabaseAsync();
        await using var requestDb = fixture.CreateDbContext();
        var id = await MigrateAndSetupAsync(requestDb);
        await SetCapacityAsync(requestDb, id);
        var clock = new TestClock();
        var resolver = new TestResolver(id);
        var schedule = new TestSchedule();
        var queue = new EfMarketCategoryInstrumentCollectionRequestStore(requestDb, resolver, clock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(new(requestDb, resolver, clock), clock, schedule);
        var publisher = new EfMarketCategoryInstrumentSnapshotStore(requestDb, resolver, clock, schedule);
        await queue.EnqueuePreviewAsync(id, BrokerEnvironmentKind.Demo, Code, "operator", Token);
        var claim = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(claim);
        var admission = OnDemandAdmission(claim);
        Assert.NotNull(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
        await using var catalogueDb = fixture.CreateDbContext();
        await new EfMarketCategorySnapshotStore(catalogueDb, resolver, clock).ReplaceAsync(new([new(Code, false)], Start), Token);

        Assert.False(await budget.IsExecutionContextStillActiveAsync(BrokerEnvironmentKind.Demo, admission, Token));
        Assert.Null(await budget.TryAdmitInstrumentCallAsync(BrokerEnvironmentKind.Demo, admission, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.SaveCompleteAsync(EmptyCollection(), EmptyProvenance(admission), Token));
        Assert.Empty(await requestDb.MarketCategoryInstrumentCollectionRuns.ToListAsync(Token));
        Assert.Equal(1, await requestDb.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
        Assert.True(await queue.ReleaseAsync(claim, MarketCategoryInstrumentRequestState.Queued, clock.UtcNow.AddSeconds(2), "Timeout", Token,
            recordTransientFailure: true));
        var interrupted = await requestDb.MarketCategoryInstrumentCollectionRequests.AsNoTracking().SingleAsync(Token);
        Assert.Equal(MarketCategoryInstrumentRequestState.Queued, interrupted.State);
        Assert.Equal("CatalogueChanged", interrupted.SafeReason);
        Assert.Equal(0, interrupted.TransientFailureCount);
        var next = await queue.ClaimAsync(id, BrokerEnvironmentKind.Demo, Guid.NewGuid(), TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(next);
        Assert.Equal(claim.RequestId, next.RequestId);
        Assert.True(next.CategorySnapshotRevision > claim.CategorySnapshotRevision);
        Assert.True(next.Fence > claim.Fence);
    }

    private async Task SetCapacityAsync(PlatformDbContext context, Guid id, int? allowance = 10)
    {
        var settings = await context.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == id, Token);
        settings.ApprovedNonTradingDailyRequestAllowance = allowance;
        await context.SaveChangesAsync(Token);
    }

    private async Task<MarketCategoryInstrumentCycleLease> AcquireScheduledAsync(
        EfMarketCategoryInstrumentCycleStore cycles, TestClock clock, int slot)
    {
        var lease = new MarketCategoryInstrumentCycleLease(BrokerEnvironmentKind.Demo, DateOnly.FromDateTime(Start.UtcDateTime),
            slot, 2, 1, Guid.NewGuid(), 0, Start.AddHours(1), "IgDemo");
        var fence = await cycles.TryAcquireLeaseAsync(lease, clock.UtcNow, TimeSpan.FromMinutes(1), Token);
        Assert.NotNull(fence);
        lease = lease with { Fence = fence.Value };
        Assert.True(await cycles.TryBeginCategoryPrerequisiteAsync(lease, clock.UtcNow, Token));
        Assert.True(await cycles.CompleteCategoryPrerequisiteAsync(lease, clock.UtcNow, true, null, Token));
        return lease;
    }

    private static MarketCategoryInstrumentRequestBudgetContext OnDemandAdmission(MarketCategoryInstrumentRequestClaim claim) =>
        new(DateOnly.FromDateTime(Start.UtcDateTime), 0, claim.Owner, claim.Fence, ScheduleWindowEndUtc: Start.AddHours(1),
            ScheduleRevision: 1, EffectiveUpdatesPerDay: 2, AppliedEndpointProfile: "IgDemo", RequestClaim: claim,
            CategoryCode: Code, CategorySnapshotRevision: claim.CategorySnapshotRevision);

    private static MarketCategoryInstrumentCollection EmptyCollection() =>
        new(BrokerEnvironmentKind.Demo, Code, new(150, [0], 1, 0), []);

    private static MarketCategoryInstrumentRunProvenance EmptyProvenance(MarketCategoryInstrumentRequestBudgetContext admission) =>
        new(Guid.NewGuid(), BrokerEnvironmentKind.Demo, "IgDemo", Code, 1, admission.TradingDay, admission.ScheduledSlot, 2,
            Start, EmptyCollection().Metadata, new(MarketCategoryInstrumentDataQualityStatus.CompleteValidated, 0, 0),
            admission.LeaseOwner, admission.LeaseFence, admission.ScheduleWindowEndUtc, admission);

    private sealed class TestSchedule : IMarketCategoryInstrumentScheduleGuard
    {
        public int Slot { get; set; }

        public async Task<bool> IsStillActiveAsync(BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, CancellationToken token) =>
            await GetActiveSlotAsync(environment, context, token) is not null;

        public Task<int?> GetActiveSlotAsync(BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, CancellationToken token) =>
            Task.FromResult<int?>(context.RequestClaim is not null || context.ScheduledSlot == Slot ? Slot : null);
    }

    private static MarketCategoryInstrumentCollectionRunEntity CompleteRun(Guid id, long? requestId, long version) => new()
    {
        CollectionId = Guid.NewGuid(),
        BrokerEnvironmentId = id,
        CategoryCode = Code,
        EndpointProfile = "IgDemo",
        CategorySnapshotRevision = 1,
        SnapshotVersion = version,
        TradingDay = DateOnly.FromDateTime(Start.UtcDateTime),
        ScheduledSlot = 0,
        EffectiveUpdatesPerDay = 1,
        RetrievedAtUtc = Start,
        PageSize = 100,
        PageCount = 1,
        ProviderTotalPages = 1,
        QualityStatus = "Complete",
        IsComplete = true,
        TriggerSource = requestId is null ? "Scheduled" : "OnDemand",
        CollectionRequestId = requestId
    };

    private async Task<Guid> MigrateAndSetupAsync(PlatformDbContext context)
    {
        await context.Database.MigrateAsync(Token);
        var id = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, Token);
        await new EfMarketCategorySnapshotStore(context, new TestResolver(id)).ReplaceAsync(new([new(Code, false)], Start), Token);
        return id;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class HeldProviderCall : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Started.TrySetResult();
            // Simulate transport finishing late even when the ownership watcher cancels it.
            await Finish.Task;
            return new(HttpStatusCode.OK);
        }
    }

    private sealed class TestCredentials : IProtectedCredentialService
    {
        public Task<IgCredentials> GetCredentialsAsync(Guid environmentId, CancellationToken cancellationToken) =>
            Task.FromResult(new IgCredentials("test-key", "test-user", "test-password"));

        public Task<IgCredentials> GetCredentialsAsync(BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CredentialPresence> GetPresenceAsync(BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ProcessorGateway(
        Func<MarketCategoryInstrumentRequestBudgetContext, CancellationToken, Task<MarketCategoryInstrumentCollectionResult>> collect)
        : IMarketCategoryInstrumentsGateway
    {
        public Task<MarketCategoryInstrumentCollectionResult> CollectCompleteAsync(BrokerEnvironmentKind environment,
            string categoryCode, MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) =>
            collect(context, cancellationToken);
    }

    private sealed class ProcessorFrequency : IMarketCategoryInstrumentFrequencyReader
    {
        public Task<MarketCategoryInstrumentFrequency> ReadAsync(BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
            Task.FromResult(new MarketCategoryInstrumentFrequency(2, null, null));
    }

    private sealed class ProcessorConfiguration : IPlatformConfigurationStore
    {
        public Task<PlatformConfigurationSnapshot> ApplyStartupConfigurationAsync(CancellationToken cancellationToken) =>
            GetCurrentAsync(cancellationToken);

        public Task<PlatformConfigurationSnapshot> GetCurrentAsync(CancellationToken cancellationToken) =>
            GetRuntimeAsync(null, null, cancellationToken);

        public Task<PlatformConfigurationSnapshot> GetRuntimeAsync(PlatformEnvironmentKind? platformEnvironment,
            BrokerEnvironmentKind? brokerEnvironment, CancellationToken cancellationToken) =>
            Task.FromResult(new PlatformConfigurationSnapshot(
                PlatformEnvironmentKind.Development, BrokerEnvironmentKind.Demo,
                new(new TimeOnly(12, 0), new TimeOnly(12, 1),
                    [DayOfWeek.Monday, DayOfWeek.Friday], WeekendBehavior.ExcludeWeekends, [], "UTC"),
                new(1, 1, 2, 10, 60), new("Recorded", null), new(true, true, true), false, true, Start, false));
    }

    private sealed class TestResolver(Guid environmentId, bool changeAfterFirstRead = false) : IAppliedBrokerEnvironmentContextResolver
    {
        private int reads;

        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            ResolveAsync(changeAfterFirstRead && ++reads > 1 ? Guid.Empty : environmentId, cancellationToken);

        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(new(id, "IG", "Demo", "Active", "Available", "IgDemo", true, true));
    }
}
