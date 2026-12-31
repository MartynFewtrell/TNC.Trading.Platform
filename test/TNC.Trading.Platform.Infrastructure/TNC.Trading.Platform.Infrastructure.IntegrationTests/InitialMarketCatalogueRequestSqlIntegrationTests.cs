using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;
using TNC.Trading.Platform.Infrastructure.Configuration.SqlServer;
using TNC.Trading.Platform.Infrastructure.Credentials.DataProtection;
using TNC.Trading.Platform.Infrastructure.Integrations.Ig;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.IntegrationTests;

[Collection("SQL Server")]
public sealed class InitialMarketCatalogueRequestSqlIntegrationTests(SqlServerDatabaseFixture fixture)
{
    private static readonly DateTimeOffset Start = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = DateOnly.FromDateTime(Start.UtcDateTime);
    private const BrokerEnvironmentKind Demo = BrokerEnvironmentKind.Demo;
    private readonly EphemeralDataProtectionProvider dataProtection = new();
    private CancellationToken Token => fixture.CancellationToken;

    /// <summary>WI1: upgrade, concurrent duplicate triggers, fresh-context recovery, and explicit retry retain one active attempt.</summary>
    [Fact]
    public async Task ClaimAsync_ShouldFenceExpiredOwner_WhenIndependentHostsContend()
    {
        await fixture.ResetDatabaseAsync();
        await using var first = fixture.CreateDbContext();
        await first.GetService<IMigrator>().MigrateAsync("20261229181014_AddMarketCategoryInstrumentTransientFailureCount", Token);
        await first.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(first);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        await using var second = fixture.CreateDbContext();
        var firstStore = CreateQueue(first, resolver, clock);
        var secondStore = CreateQueue(second, resolver, clock);

        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.SetupRequired,
            (await firstStore.AdmitAsync(applied, Demo, null, Token)).Outcome);
        Assert.Empty(await first.InitialMarketCatalogueRequests.ToListAsync(Token));
        await ConfigureAsync(first, applied, clock);
        var admitted = await Task.WhenAll(firstStore.AdmitAsync(applied, Demo, null, Token),
            secondStore.AdmitAsync(applied, Demo, null, Token));
        Assert.Equal(admitted[0], admitted[1]);
        Assert.Equal(1, await second.InitialMarketCatalogueRequests.CountAsync(Token));

        var claims = await Task.WhenAll(firstStore.ClaimAsync(applied, Demo, Token), secondStore.ClaimAsync(applied, Demo, Token));
        var original = Assert.Single(claims.OfType<InitialMarketCatalogueClaim>());
        Assert.True(await firstStore.MarkRunningAsync(original, Token));
        clock.Now = original.ExpiresAtUtc;

        await using var restarted = fixture.CreateDbContext();
        var restartedStore = CreateQueue(restarted, resolver, clock);
        Assert.Equal(InitialMarketCatalogueState.Running, (await restartedStore.GetStatusAsync(applied.BrokerEnvironmentId, Token))?.State);
        var recovered = Assert.IsType<InitialMarketCatalogueClaim>(await restartedStore.ClaimAsync(applied, Demo, Token));
        Assert.Equal(original.RequestId, recovered.RequestId);
        Assert.NotEqual(original.Fence, recovered.Fence);
        await firstStore.FinishAsync(original, InitialMarketCatalogueState.Failed, null, MarketCategoriesFailureCategory.Timeout, Token);
        Assert.False(await firstStore.MarkRunningAsync(original, Token));
        await restartedStore.FinishAsync(recovered, InitialMarketCatalogueState.Failed, null, MarketCategoriesFailureCategory.Rejected, Token);

        Assert.Equal(InitialMarketCatalogueState.Failed,
            (await secondStore.AdmitAsync(applied, Demo, null, Token)).Status?.State);
        var retried = await Task.WhenAll(secondStore.AdmitAsync(applied, Demo, original.RequestId, Token),
            restartedStore.AdmitAsync(applied, Demo, original.RequestId, Token));
        var accepted = Assert.Single(retried, result => result.Outcome == InitialMarketCatalogueAdmissionOutcome.Accepted);
        var stale = Assert.Single(retried, result => result.Outcome == InitialMarketCatalogueAdmissionOutcome.RetryNotAvailable);
        Assert.Equal(accepted.Status, stale.Status);
        Assert.Equal(InitialMarketCatalogueState.Queued, accepted.Status?.State);

        var successor = Assert.IsType<InitialMarketCatalogueClaim>(await restartedStore.ClaimAsync(applied, Demo, Token));
        Assert.Equal(accepted.Status?.RequestId, successor.RequestId);
        Assert.NotEqual(original.RequestId, successor.RequestId);
        Assert.True(await restartedStore.MarkRunningAsync(successor, Token));
        await restartedStore.FinishAsync(successor, InitialMarketCatalogueState.Failed, null, MarketCategoriesFailureCategory.Timeout, Token);

        var delayed = await secondStore.AdmitAsync(applied, Demo, original.RequestId, Token);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.RetryNotAvailable, delayed.Outcome);
        Assert.Equal(successor.RequestId, delayed.Status?.RequestId);
        Assert.True(delayed.Status?.RetryEligible);
        Assert.Equal(2, await restarted.InitialMarketCatalogueRequests.CountAsync(Token));
    }

    /// <summary>WI1: another context can remove eligibility after a successful read; admission must not insert using that stale result.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdmitAsync_WhenSetupIsRemovedAfterPreflight_ReturnsSetupRequiredWithNoRow(bool removeCredential)
    {
        await fixture.ResetDatabaseAsync();
        await using var admissionDb = fixture.CreateDbContext();
        await admissionDb.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(admissionDb);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        await ConfigureAsync(admissionDb, applied, clock);
        var frequency = new EfMarketCategoryInstrumentFrequencyStore(admissionDb, resolver);
        var setup = new InitialMarketCatalogueSetup(frequency, CreateCredentials(admissionDb, clock));
        Assert.NotNull(await setup.ReadConfiguredFrequencyAsync(applied.BrokerEnvironmentId, Demo, Token));

        await using var changeDb = fixture.CreateDbContext();
        if (removeCredential)
        {
            Assert.Equal(1, await changeDb.ProtectedCredentials.Where(item =>
                item.BrokerEnvironmentId == applied.BrokerEnvironmentId && item.CredentialType == "ApiKey").ExecuteDeleteAsync(Token));
        }
        else
        {
            Assert.Equal(1, await changeDb.InstrumentCollectionSettings.Where(item =>
                item.BrokerEnvironmentId == applied.BrokerEnvironmentId).ExecuteUpdateAsync(setters =>
                setters.SetProperty(item => item.ApprovedNonTradingDailyRequestAllowance, 0), Token));
        }

        var handler = new RequestInitialMarketCatalogueHandler(resolver, CreateQueue(admissionDb, resolver, clock));
        var result = await handler.HandleAsync(applied.BrokerEnvironmentId, null, Token);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.SetupRequired, result.Outcome);
        Assert.Null(result.Status);
        Assert.Empty(await changeDb.InitialMarketCatalogueRequests.AsNoTracking().ToListAsync(Token));
    }

    /// <summary>WI1: switching environments does not reassign a request or let an old-environment attempt publish.</summary>
    [Fact]
    public async Task PublishAsync_ShouldRemainEnvironmentScoped_WhenAppliedEnvironmentChanges()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(context);
        var other = applied with { BrokerEnvironmentId = Guid.NewGuid() };
        context.BrokerEnvironments.Add(new BrokerEnvironmentEntity
        {
            BrokerEnvironmentId = other.BrokerEnvironmentId, Name = "Fixture Alternate Demo", NormalizedName = "FIXTURE ALTERNATE DEMO",
            Provider = "IG", Kind = "Demo", Lifecycle = "Active", Availability = "Available", EndpointProfile = "IgDemo"
        });
        var selection = await context.BrokerEnvironmentSelections.SingleAsync(Token);
        selection.AppliedBrokerEnvironmentId = applied.BrokerEnvironmentId;
        await context.SaveChangesAsync(Token);
        var resolver = new SqlAppliedBrokerEnvironmentContextResolver(context);
        var clock = new TestClock();
        await ConfigureAsync(context, applied, clock);
        var queue = CreateQueue(context, resolver, clock);
        await queue.AdmitAsync(applied, Demo, null, Token);
        var claim = Assert.IsType<InitialMarketCatalogueClaim>(await queue.ClaimAsync(applied, Demo, Token));
        Assert.True(await queue.MarkRunningAsync(claim, Token));
        selection.AppliedBrokerEnvironmentId = other.BrokerEnvironmentId;
        await context.SaveChangesAsync(Token);
        Assert.Null(await queue.GetStatusAsync(other.BrokerEnvironmentId, Token));
        Assert.Null(await queue.ClaimAsync(other, Demo, Token));
        await Assert.ThrowsAsync<MarketCategoryInstrumentEnvironmentChangedException>(() => queue.AdmitAsync(applied, Demo, null, Token));

        await using var publishing = fixture.CreateDbContext();
        var snapshots = new EfMarketCategorySnapshotStore(publishing, new SqlAppliedBrokerEnvironmentContextResolver(publishing), clock, new Guard());
        await Assert.ThrowsAsync<MarketCategoryInstrumentEnvironmentChangedException>(() =>
            snapshots.ReplaceManualScheduledAsync(Snapshot("old-environment"), Demo, BudgetContext(claim), Token));
        Assert.Empty(await context.MarketCategoryCatalogStates.ToListAsync(Token));
        Assert.Equal(InitialMarketCatalogueState.Running, (await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token))?.State);
    }

    /// <summary>WI1: the real shared allowance is charged per call, and optional replay cannot proceed outside the guard.</summary>
    [Fact]
    public async Task ReserveAsync_ShouldRespectSharedSpendAndSchedule_WhenClaimIsCurrent()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(context);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        var guard = new Guard();
        await ConfigureAsync(context, applied, clock, allowance: 2);
        var queue = CreateQueue(context, resolver, clock);
        await queue.AdmitAsync(applied, Demo, null, Token);
        var claim = Assert.IsType<InitialMarketCatalogueClaim>(await queue.ClaimAsync(applied, Demo, Token));
        var cycleStore = new EfMarketCategoryInstrumentCycleStore(context, resolver, clock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(cycleStore, clock, guard);
        var contextForCall = BudgetContext(claim);

        Assert.True(await cycleStore.TryConsumeManualRequestBudgetAsync(Demo, Day, 0, 1, Start, Start.AddHours(1), 1, Token));
        Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceExceeded,
            await budget.CheckFitAsync(Demo, contextForCall, 2, 2, Token));
        await Assert.ThrowsAsync<InitialMarketCatalogueClaimLostException>(() => budget.TryReserveAsync(Demo, contextForCall, Token));
        Assert.True(await queue.MarkRunningAsync(claim, Token));
        Assert.True(await budget.TryReserveAsync(Demo, contextForCall, Token));
        Assert.False(await budget.TryReserveAsync(Demo, contextForCall, Token));
        guard.Active = false;
        Assert.False(await budget.TryReserveAsync(Demo, contextForCall, Token));
        var cycle = await context.InstrumentCollectionCycleStates.AsNoTracking().SingleAsync(Token);
        Assert.Equal(2, cycle.UsedRequestBudget);
        Assert.Equal("Pending", cycle.Outcome);
    }

    /// <summary>WI1: scheduled and initial catalogue admission exclude each other before provider spend.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderAdmission_ShouldDeferTheContender_WithoutConsumingTheSlot(bool scheduledFirst)
    {
        await fixture.ResetDatabaseAsync();
        await using var initialDb = fixture.CreateDbContext();
        await initialDb.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(initialDb);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        await ConfigureAsync(initialDb, applied, clock);
        var queue = CreateQueue(initialDb, resolver, clock);
        await queue.AdmitAsync(applied, Demo, null, Token);
        var claim = Assert.IsType<InitialMarketCatalogueClaim>(await queue.ClaimAsync(applied, Demo, Token));

        await using var scheduledDb = fixture.CreateDbContext();
        var cycles = new EfMarketCategoryInstrumentCycleStore(scheduledDb, resolver, clock);
        var duration = TimeSpan.FromMinutes(2);
        var lease = new MarketCategoryInstrumentCycleLease(Demo, Day, 0, 1, 1, Guid.NewGuid(), 0, Start.AddHours(1), "IgDemo");
        if (scheduledFirst)
        {
            Assert.NotNull(await cycles.TryAcquireLeaseAsync(lease, clock.Now, duration, Token));
            Assert.False(await queue.MarkRunningAsync(claim, Token));
            Assert.Equal(InitialMarketCatalogueState.Queued, (await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token))?.State);
            Assert.Equal(0, (await scheduledDb.InstrumentCollectionCycleStates.AsNoTracking().SingleAsync(Token)).CategoryPrerequisiteAttempts);
        }
        else
        {
            Assert.True(await queue.MarkRunningAsync(claim, Token));
            Assert.Null(await cycles.TryAcquireLeaseAsync(lease, clock.Now, duration, Token));
            Assert.Empty(await scheduledDb.InstrumentCollectionCycleStates.ToListAsync(Token));

            clock.Now = claim.ExpiresAtUtc;
            var recovered = Assert.IsType<InitialMarketCatalogueClaim>(await queue.ClaimAsync(applied, Demo, Token));
            Assert.Equal(InitialMarketCatalogueState.Queued, (await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token))?.State);
            Assert.NotNull(await cycles.TryAcquireLeaseAsync(lease, clock.Now, duration, Token));
            Assert.False(await queue.MarkRunningAsync(recovered, Token));
        }
    }

    /// <summary>WI1: a scheduled winner cannot be overwritten by late first-load publication; a successful first load completes atomically.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_ShouldRetainWinningCatalogue_AndCompleteRequest(bool scheduledWins)
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(context);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        await ConfigureAsync(context, applied, clock);
        var queue = CreateQueue(context, resolver, clock);
        var guard = new Guard();
        await queue.AdmitAsync(applied, Demo, null, Token);
        var claim = Assert.IsType<InitialMarketCatalogueClaim>(await queue.ClaimAsync(applied, Demo, Token));
        Assert.True(await queue.MarkRunningAsync(claim, Token));

        await using var publishContext = fixture.CreateDbContext();
        var snapshots = new EfMarketCategorySnapshotStore(publishContext, resolver, clock, guard);
        if (scheduledWins)
        {
            var owner = Guid.NewGuid();
            context.InstrumentCollectionCycleStates.Add(new InstrumentCollectionCycleStateEntity
            {
                BrokerEnvironmentId = applied.BrokerEnvironmentId, TradingDay = Day, ScheduledSlot = 0, ScheduleRevision = 1,
                Outcome = "Running", CategoryPrerequisite = "Running", CategoryPrerequisiteLeaseFence = 1,
                LeaseOwner = owner, LeaseFence = 1, LeaseExpiresAtUtc = Start.AddMinutes(2)
            });
            await context.SaveChangesAsync(Token);
            await snapshots.ReplaceScheduledAsync(Snapshot("scheduled"),
                new(Demo, Day, 0, 1, 1, owner, 1, Start.AddHours(1), "IgDemo"), Token);
            await Assert.ThrowsAsync<InitialMarketCatalogueClaimLostException>(() =>
                snapshots.ReplaceManualScheduledAsync(Snapshot("first-load"), Demo, BudgetContext(claim), Token));
            await queue.FinishAsync(claim, InitialMarketCatalogueState.Queued, null, null, Token);
        }
        else
        {
            await snapshots.ReplaceManualScheduledAsync(Snapshot("first-load"), Demo, BudgetContext(claim), Token);
        }

        var snapshot = Assert.IsType<MarketCategorySnapshot>(await snapshots.GetAsync(applied.BrokerEnvironmentId, Token));
        Assert.Equal(scheduledWins ? "scheduled" : "first-load", Assert.Single(snapshot.Categories).Code);
        Assert.Equal(1L, snapshot.Revision);
        Assert.Equal(InitialMarketCatalogueState.Completed, (await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token))?.State);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.SnapshotAlreadySaved,
            (await queue.AdmitAsync(applied, Demo, null, Token)).Outcome);
    }

    /// <summary>WI1: crossing the noon slot during login preserves one attempt; exact close or lease expiry during catalogue delivery prevents publication.</summary>
    [Theory]
    [InlineData("slot", nameof(InitialMarketCatalogueState.Completed))]
    [InlineData("close", nameof(InitialMarketCatalogueState.WaitingForWindow))]
    [InlineData("lease", nameof(InitialMarketCatalogueState.Running))]
    public async Task ProcessNextAsync_WhenClockCrossesBoundary_OnlyPublishesWithinTheFencedWindow(
        string boundary, string expected)
    {
        await fixture.ResetDatabaseAsync();
        await using var db = fixture.CreateDbContext();
        await db.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(db);
        var resolver = new Resolver(applied);
        var clock = new TestClock
        {
            Now = boundary switch
            {
                "close" => Start.AddHours(4).AddSeconds(-30),
                "lease" => Start.AddMinutes(1),
                _ => Start.AddSeconds(-30)
            }
        };
        var startedAt = clock.Now;
        await ConfigureAsync(db, applied, clock, allowance: 2, updatesPerDay: 2);
        var queue = CreateQueue(db, resolver, clock);
        var request = await queue.AdmitAsync(applied, Demo, null, Token);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.Accepted, request.Outcome);
        using var transport = new CatalogueTransport(method =>
        {
            if (boundary == "slot" && method == HttpMethod.Post)
            {
                clock.Now = Start; // 08:00–16:00 UTC with two slots: noon opens slot 1.
            }
            else if (method == HttpMethod.Get)
            {
                clock.Now = boundary switch
                {
                    "close" => Start.AddHours(4),
                    "lease" => startedAt.AddMinutes(2),
                    _ => clock.Now
                };
            }
        });
        using var client = new HttpClient(transport);
        var processor = CreateProcessor(db, resolver, queue, clock, client);
        await processor.ProcessNextAsync(Token);

        var snapshot = await db.MarketCategoryCatalogStates.AsNoTracking().SingleOrDefaultAsync(Token);
        var status = await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token);
        Assert.Equal(expected, status?.State.ToString());
        Assert.Equal(request.Status?.RequestId, status?.RequestId);
        if (boundary == "slot")
        {
            Assert.NotNull(snapshot);
            Assert.Equal(1L, snapshot.Revision);
            Assert.Equal("FX", (await db.MarketCategories.AsNoTracking().SingleAsync(Token)).Code);
            await processor.ProcessNextAsync(Token);
            Assert.Equal(1L, (await db.MarketCategoryCatalogStates.AsNoTracking().SingleAsync(Token)).Revision);
        }
        else
        {
            Assert.Null(snapshot);
            Assert.Empty(await db.MarketCategories.AsNoTracking().ToListAsync(Token));
        }

        Assert.Equal([HttpMethod.Post, HttpMethod.Get], transport.Calls);
        Assert.Equal(2, await db.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
        Assert.Equal(1, await db.InitialMarketCatalogueRequests.CountAsync(Token));
    }

    /// <summary>WI1: the real SQL budget stops the real gateway before any transport call for both insufficient capacity and exhausted spend.</summary>
    [Theory]
    [InlineData(1, 0, nameof(InitialMarketCatalogueState.WaitingForSetup), MarketCategoriesFailureCategory.AllowanceTooSmall)]
    [InlineData(2, 2, nameof(InitialMarketCatalogueState.WaitingForAllowance), null)]
    public async Task ProcessNextAsync_WhenBudgetDeniesAttempt_SavesDistinctOutcomeWithoutProviderCalls(
        int capacity, int spent, string expected, MarketCategoriesFailureCategory? failure)
    {
        await fixture.ResetDatabaseAsync();
        await using var db = fixture.CreateDbContext();
        await db.Database.MigrateAsync(Token);
        var applied = await ReadDemoAsync(db);
        var resolver = new Resolver(applied);
        var clock = new TestClock();
        await ConfigureAsync(db, applied, clock, allowance: capacity);
        var queue = CreateQueue(db, resolver, clock);
        var request = await queue.AdmitAsync(applied, Demo, null, Token);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.Accepted, request.Outcome);
        if (spent > 0)
        {
            Assert.True(await new EfMarketCategoryInstrumentCycleStore(db, resolver, clock)
                .TryConsumeManualRequestBudgetAsync(Demo, Day, 0, 1, Start, Start.AddHours(4), spent, Token));
        }

        using var transport = new CatalogueTransport(_ => throw new InvalidOperationException("Provider call was not expected."));
        using var client = new HttpClient(transport);
        await CreateProcessor(db, resolver, queue, clock, client).ProcessNextAsync(Token);

        await using var reader = fixture.CreateDbContext();
        var status = Assert.IsType<InitialMarketCatalogueStatus>(await CreateQueue(reader, resolver, clock)
            .GetStatusAsync(applied.BrokerEnvironmentId, Token));
        Assert.Equal(expected, status.State.ToString());
        Assert.Equal(failure, status.Failure);
        Assert.False(status.RetryEligible);
        Assert.Empty(transport.Calls);
        Assert.Equal(spent, await reader.InstrumentCollectionCycleStates.SumAsync(item => item.UsedRequestBudget, Token));
        Assert.Empty(await reader.MarketCategoryCatalogStates.ToListAsync(Token));

        if (failure == MarketCategoriesFailureCategory.AllowanceTooSmall)
        {
            Assert.Equal(InitialMarketCatalogueAdmissionOutcome.RetryNotAvailable,
                (await queue.AdmitAsync(applied, Demo, status.RequestId, Token)).Outcome);
            Assert.Equal(1, await reader.InstrumentCollectionSettings.Where(item =>
                item.BrokerEnvironmentId == applied.BrokerEnvironmentId).ExecuteUpdateAsync(setters =>
                setters.SetProperty(item => item.ApprovedNonTradingDailyRequestAllowance, 2), Token));
            using var resumedTransport = new CatalogueTransport(_ => { });
            using var resumedClient = new HttpClient(resumedTransport);
            await CreateProcessor(db, resolver, queue, clock, resumedClient).ProcessNextAsync(Token);
            var completed = Assert.IsType<InitialMarketCatalogueStatus>(await queue.GetStatusAsync(applied.BrokerEnvironmentId, Token));
            Assert.Equal(status.RequestId, completed.RequestId);
            Assert.Equal(InitialMarketCatalogueState.Completed, completed.State);
            Assert.Null(completed.Failure);
            Assert.Equal([HttpMethod.Post, HttpMethod.Get], resumedTransport.Calls);
            Assert.Equal(1, await reader.InitialMarketCatalogueRequests.CountAsync(Token));
        }
    }

    private InitialMarketCatalogueRequestProcessor CreateProcessor(PlatformDbContext db, Resolver resolver,
        EfInitialMarketCatalogueRequestStore queue, TestClock clock, HttpClient client)
    {
        var credentials = CreateCredentials(db, clock);
        var frequency = new EfMarketCategoryInstrumentFrequencyStore(db, resolver);
        var policy = new MarketCategoryInstrumentSchedulePolicy(new TradingScheduleGate(), clock);
        var configuration = new PlatformConfigurationService(new ProcessorConfiguration());
        var guard = new MarketCategoryInstrumentScheduleGuard(configuration, resolver, frequency, policy, clock);
        var budget = new EfMarketCategoryInstrumentRequestBudget(new(db, resolver, clock), clock, guard);
        var gateway = new IgMarketCategoriesGateway(client, credentials, resolver, budget, new IgProviderRequestThrottle(TimeSpan.Zero));
        var publisher = new EfMarketCategorySnapshotStore(db, resolver, clock, guard);
        return new(resolver, queue, new(frequency, credentials), configuration, policy, clock, budget, new(gateway, publisher, clock, guard));
    }

    private EfInitialMarketCatalogueRequestStore CreateQueue(PlatformDbContext db, IAppliedBrokerEnvironmentContextResolver resolver,
        TestClock clock) => new(db, resolver, CreateCredentials(db, clock), clock);

    private ProtectedCredentialService CreateCredentials(PlatformDbContext db, TestClock clock) => new(db, dataProtection, clock);

    private async Task ConfigureAsync(PlatformDbContext db, AppliedBrokerEnvironmentContext applied, TestClock clock,
        int allowance = 10, int updatesPerDay = 1)
    {
        var id = applied.BrokerEnvironmentId;
        var settings = await db.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == id, Token);
        settings.CurrentUpdatesPerDay = updatesPerDay;
        settings.ApprovedNonTradingDailyRequestAllowance = allowance;
        await CreateCredentials(db, clock).UpdateAsync(id, "fixture-key", "fixture-id", "fixture-password", "test", Token);
        await db.SaveChangesAsync(Token);
    }

    private async Task<AppliedBrokerEnvironmentContext> ReadDemoAsync(PlatformDbContext db) =>
        new(await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(db, Token), "IG", "Demo", "Active", "Available", "IgDemo", true, true);

    private static MarketCategorySnapshot Snapshot(string code) => new([new(code, false)], Start);

    private static MarketCategoryInstrumentRequestBudgetContext BudgetContext(InitialMarketCatalogueClaim claim) =>
        new(Day, 0, claim.Fence, 0, ScheduleWindowEndUtc: Start.AddHours(1), ScheduleRevision: 1,
            AppliedEndpointProfile: "IgDemo", IsManualOperation: true, BrokerEnvironmentId: claim.BrokerEnvironmentId,
            CallDeadlineUtc: claim.ExpiresAtUtc, InitialCatalogueClaim: claim);

    private sealed class TestClock : TimeProvider, IMarketCategoryInstrumentClock
    {
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => throw new NotSupportedException();
        // Advance only the UTC clock to exercise the real boundary checks without timer races.
        public CancellationTokenSource CreateDeadlineCancellationSource(TimeSpan delay) => new();
    }

    private sealed class CatalogueTransport(Action<HttpMethod> advance) : HttpMessageHandler
    {
        public List<HttpMethod> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request.Method);
            advance(request.Method);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Method == HttpMethod.Post)
            {
                Assert.EndsWith("/session", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
                response.Content = JsonContent.Create(new { currentAccountId = "test" });
                response.Headers.Add("CST", "fixture-cst");
                response.Headers.Add("X-SECURITY-TOKEN", "fixture-token");
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.EndsWith("/categories", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
                response.Content = JsonContent.Create(new { categories = new[] { new { code = "FX", nonTradeable = false } } });
            }

            return Task.FromResult(response);
        }
    }

    private sealed class ProcessorConfiguration : IPlatformConfigurationStore
    {
        public Task<PlatformConfigurationSnapshot> ApplyStartupConfigurationAsync(CancellationToken cancellationToken) =>
            GetCurrentAsync(cancellationToken);

        public Task<PlatformConfigurationSnapshot> GetCurrentAsync(CancellationToken cancellationToken) =>
            GetRuntimeAsync(null, null, cancellationToken);

        public Task<PlatformConfigurationSnapshot> GetRuntimeAsync(PlatformEnvironmentKind? platform, BrokerEnvironmentKind? kind,
            CancellationToken cancellationToken) => Task.FromResult(new PlatformConfigurationSnapshot(
                PlatformEnvironmentKind.Development, Demo,
                new(new(8, 0), new(16, 0), [DayOfWeek.Thursday], WeekendBehavior.ExcludeWeekends, [], "UTC"),
                new(1, 1, 2, 10, 60), new("Recorded", null), new(true, true, true), false, true, Start, false));
    }

    private sealed class Resolver(AppliedBrokerEnvironmentContext applied) : IAppliedBrokerEnvironmentContextResolver
    {
        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(applied);
        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Guard : IMarketCategoryInstrumentScheduleGuard
    {
        public bool Active { get; set; } = true;
        public Task<bool> IsStillActiveAsync(BrokerEnvironmentKind environment, MarketCategoryInstrumentRequestBudgetContext context,
            CancellationToken cancellationToken) => Task.FromResult(Active);
    }
}
