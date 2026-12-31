using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

namespace TNC.Trading.Platform.Infrastructure.IntegrationTests;

[Collection("SQL Server")]
public sealed class MarketCategoryInstrumentSqlIntegrationTests(SqlServerDatabaseFixture fixture)
{
    /// <summary>WI1: clean migrations create the instrument and request schema with filtered uniqueness, a one-update default, and no invented allowance.</summary>
    [Fact]
    public async Task MigrateAsync_ShouldCreateInstrumentSchemaAndDefaults_WhenDatabaseIsEmpty()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();

        var tables = await context.Database.SqlQueryRaw<string>(
                "SELECT TABLE_NAME AS [Value] FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME IN ('MarketCategoryInterestStates', 'MarketCategoryInterests', 'InstrumentCollectionSettings', 'InstrumentCollectionCycleStates', 'InstrumentCollectionCategoryAttempts', 'MarketCategoryInstrumentCatalogStates', 'MarketCategoryInstruments', 'MarketCategoryInstrumentCollectionRuns', 'MarketCategoryInstrumentObservations', 'MarketCategoryInstrumentCollectionRequests')")
            .ToListAsync();
        Assert.Equal(10, tables.Count);
        Assert.Equal(await context.BrokerEnvironments.CountAsync(), await context.InstrumentCollectionSettings.CountAsync());
        Assert.All(await context.InstrumentCollectionSettings.ToListAsync(), item =>
        {
            Assert.Equal(1, item.CurrentUpdatesPerDay);
            Assert.Null(item.ApprovedNonTradingDailyRequestAllowance);
        });

        var successIndexCount = await context.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE object_id = OBJECT_ID(N'MarketCategoryInstrumentCollectionRuns') AND is_unique = 1 AND filter_definition LIKE N'%IsComplete%'")
            .SingleAsync();
        Assert.Equal(2, successIndexCount);
        var activeIndexCount = await context.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE object_id = OBJECT_ID(N'MarketCategoryInstrumentCollectionRequests') AND is_unique = 1 AND filter_definition LIKE N'%Running%'")
            .SingleAsync();
        Assert.Equal(1, activeIndexCount);
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies settings corruption or missing initialization is fail-closed instead of silently creating frequency and request-budget policy.</summary>
    [Fact]
    public async Task FrequencyStore_ShouldRejectMissingSettings_WhenReadingOrSaving()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        context.InstrumentCollectionSettings.Remove(
            await context.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == environmentId, fixture.CancellationToken));
        await context.SaveChangesAsync(fixture.CancellationToken);

        var store = new EfMarketCategoryInstrumentFrequencyStore(context, new FakeResolver(environmentId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(BrokerEnvironmentKind.Demo, fixture.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(
            BrokerEnvironmentKind.Demo,
            new MarketCategoryInstrumentFrequency(1, 2, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1), 100),
            fixture.CancellationToken));
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies identical categories and EPICs in two IG environments have independent current versions and immutable observations.</summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPartitionSnapshotAndHistory_WhenAppliedEnvironmentDiffers()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var demoId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var liveId = Guid.NewGuid();
        context.BrokerEnvironments.Add(new BrokerEnvironmentEntity
        {
            BrokerEnvironmentId = liveId,
            Name = "IG Live",
            NormalizedName = "IG LIVE",
            Provider = "IG",
            Kind = "Live",
            Lifecycle = "Active",
            Availability = "Available",
            EndpointProfile = "IgLive"
        });
        context.InstrumentCollectionSettings.Add(new InstrumentCollectionSettingsEntity
        {
            BrokerEnvironmentId = liveId,
            CurrentUpdatesPerDay = 1
        });
        await context.SaveChangesAsync(fixture.CancellationToken);
        var demoResolver = new FakeResolver(demoId);
        var liveResolver = new FakeResolver(liveId, "Live", "IgLive");
        await new EfMarketCategorySnapshotStore(context, demoResolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        await new EfMarketCategorySnapshotStore(context, liveResolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var demoLease = await PrepareCycleAsync(context, demoResolver, BrokerEnvironmentKind.Demo, day, 0);
        var liveLease = await PrepareCycleAsync(context, liveResolver, BrokerEnvironmentKind.Live, day, 0);
        await new EfMarketCategoryInstrumentSnapshotStore(context, demoResolver).SaveCompleteAsync(
            Collection("CAT", Instrument("SHARED-EPIC")),
            Provenance("CAT", day, 0, Guid.NewGuid(), 1, demoLease.Owner, demoLease.Fence, BrokerEnvironmentKind.Demo),
            fixture.CancellationToken);
        await new EfMarketCategoryInstrumentSnapshotStore(context, liveResolver).SaveCompleteAsync(
            CollectionFor("CAT", BrokerEnvironmentKind.Live, Instrument("SHARED-EPIC")),
            Provenance("CAT", day, 0, Guid.NewGuid(), 1, liveLease.Owner, liveLease.Fence, BrokerEnvironmentKind.Live, "IgLive"),
            fixture.CancellationToken);

        await using var verificationContext = fixture.CreateDbContext();
        var demoPage = await new EfMarketCategoryInstrumentSnapshotStore(verificationContext, demoResolver)
            .ReadPageAsync(new(BrokerEnvironmentKind.Demo, "CAT", 1, null, 10), fixture.CancellationToken);
        var livePage = await new EfMarketCategoryInstrumentSnapshotStore(verificationContext, liveResolver)
            .ReadPageAsync(new(BrokerEnvironmentKind.Live, "CAT", 1, null, 10), fixture.CancellationToken);
        Assert.Single(demoPage!.Instruments);
        Assert.Single(livePage!.Instruments);
        Assert.Equal(2, await verificationContext.MarketCategoryInstrumentObservations.CountAsync());
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies a committed run and complete field set can be reconstructed from a fresh context and read with ordinal keyset paging from one snapshot version.</summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPersistHistoryAndReadCurrentPage_WhenCompleteCollectionIsSaved()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(context, resolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var lease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, day, 0);
        var provenance = Provenance("CAT", day, 0, Guid.NewGuid(), 2, lease.Owner, lease.Fence);
        var collection = Collection("CAT", Instrument("EPIC-A"), Instrument("EPIC-B"));

        var saved = await new EfMarketCategoryInstrumentSnapshotStore(context, resolver)
            .SaveCompleteAsync(collection, provenance, fixture.CancellationToken);
        const string categoryCode = "CAT";
        await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM [MarketCategories] WHERE [BrokerEnvironmentId] = {environmentId} AND [Code] = {categoryCode}",
            fixture.CancellationToken));

        await using var verificationContext = fixture.CreateDbContext();
        var writerReader = new EfMarketCategoryInstrumentSnapshotStore(verificationContext, resolver);
        var firstPage = await writerReader.ReadPageAsync(
            new(BrokerEnvironmentKind.Demo, "CAT", saved.SnapshotVersion, null, 1), fixture.CancellationToken);
        Assert.NotNull(firstPage);
        Assert.Equal("EPIC-A", firstPage.Instruments.Single().Epic);
        Assert.Equal("EPIC-A", firstPage.NextEpic);
        var secondPage = await writerReader.ReadPageAsync(
            new(BrokerEnvironmentKind.Demo, "CAT", saved.SnapshotVersion, firstPage.NextEpic, 1), fixture.CancellationToken);
        Assert.NotNull(secondPage);
        var instrument = secondPage.Instruments.Single();
        Assert.Equal("EPIC-B", instrument.Epic);
        Assert.Equal(100m, instrument.Bid);
        Assert.Equal(101m, instrument.Offer);
        Assert.Equal(1L, instrument.Popularity);
        Assert.Equal(1, await verificationContext.MarketCategoryInstrumentCollectionRuns.CountAsync());
        Assert.Equal(2, await verificationContext.MarketCategoryInstrumentObservations.CountAsync());
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Items 2 and 3.
    /// Verifies: a complete IG-style collection with pages 0 and 1 publishes all 151 instruments and their paging evidence.
    /// Expected: a fresh reader sees all instruments and the retained run records both provider pages.
    /// Why: a zero-based gateway result must not be rejected or partially saved by the SQL publication boundary.
    /// </summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPublishAllResults_WhenProviderPagesStartAtZero()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(context, resolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var lease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, day, 0);
        var instruments = Enumerable.Range(0, 151).Select(index => Instrument($"EPIC-{index:D3}")).ToArray();
        var collection = Collection("CAT", instruments) with
        {
            Metadata = new MarketCategoryInstrumentCollectionMetadata(150, [0, 1], 2, 151)
        };

        var saved = await new EfMarketCategoryInstrumentSnapshotStore(context, resolver)
            .SaveCompleteAsync(
                collection,
                Provenance("CAT", day, 0, Guid.NewGuid(), 151, lease.Owner, lease.Fence) with
                {
                    CollectionMetadata = collection.Metadata
                },
                fixture.CancellationToken);

        Assert.Equal(151, saved.Instruments.Count);
        await using var verificationContext = fixture.CreateDbContext();
        var reader = new EfMarketCategoryInstrumentSnapshotStore(verificationContext, resolver);
        var firstPage = await reader
            .ReadPageAsync(new(BrokerEnvironmentKind.Demo, "CAT", saved.SnapshotVersion, null, 100), fixture.CancellationToken);
        Assert.NotNull(firstPage);
        Assert.Equal(instruments.Take(100).Select(item => item.Epic), firstPage.Instruments.Select(item => item.Epic));
        Assert.Equal("EPIC-099", firstPage.NextEpic);
        var secondPage = await reader
            .ReadPageAsync(new(BrokerEnvironmentKind.Demo, "CAT", saved.SnapshotVersion, firstPage.NextEpic, 100), fixture.CancellationToken);
        Assert.NotNull(secondPage);
        Assert.Equal(instruments.Skip(100).Select(item => item.Epic), secondPage.Instruments.Select(item => item.Epic));
        Assert.Null(secondPage.NextEpic);
        Assert.Equal(151, await verificationContext.MarketCategoryInstruments.CountAsync());
        Assert.Equal(151, await verificationContext.MarketCategoryInstrumentObservations.CountAsync());
        var run = await verificationContext.MarketCategoryInstrumentCollectionRuns.SingleAsync();
        Assert.Equal(2, run.PageCount);
        Assert.Equal(150, run.PageSize);
        Assert.Equal(2, run.ProviderTotalPages);
        Assert.Equal(151, run.ProviderTotalResults);
        Assert.Equal(151, run.ResultCount);
    }

    /// <summary>
    /// Trace: Work Item 2. Publishes 101 pages and 15,001 instruments in the scheduled transaction.
    /// A new context must see the complete run, all current rows and every retained observation.
    /// </summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPublishAllRows_WhenProviderTotalsExceedFormerCaps()
    {
        const int pageCount = 101;
        const int resultCount = 15_001;
        var token = fixture.CancellationToken;
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(token);
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, token);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(context, resolver).ReplaceAsync(CategorySnapshot("CAT"), token);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var lease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, day, 0);
        var metadata = new MarketCategoryInstrumentCollectionMetadata(150, Enumerable.Range(0, pageCount).ToArray(), pageCount, resultCount);
        var instruments = Enumerable.Range(0, resultCount).Select(index => Instrument($"EPIC-{index:D5}")).ToArray();
        var runId = Guid.NewGuid();

        var saved = await new EfMarketCategoryInstrumentSnapshotStore(context, resolver).SaveCompleteAsync(
            Collection("CAT", instruments) with { Metadata = metadata },
            Provenance("CAT", day, 0, runId, resultCount, lease.Owner, lease.Fence) with { CollectionMetadata = metadata },
            token);

        Assert.Equal(resultCount, saved.Instruments.Count);
        await using var verification = fixture.CreateDbContext();
        var run = await verification.MarketCategoryInstrumentCollectionRuns.SingleAsync(token);
        Assert.Equal(runId, run.CollectionId);
        Assert.True(run.IsComplete);
        Assert.Equal(pageCount, run.PageCount);
        Assert.Equal(pageCount, run.ProviderTotalPages);
        Assert.Equal(resultCount, run.ProviderTotalResults);
        Assert.Equal(resultCount, await verification.MarketCategoryInstruments.CountAsync(token));
        Assert.Equal(resultCount, await verification.MarketCategoryInstrumentObservations.CountAsync(token));
    }

    /// <summary>
    /// Trace: Work Item 2. Checks the SQL fit decision without spending; a charge from the
    /// manual catalogue path must reduce what a different slot sees for the same trading day.
    /// </summary>
    [Fact]
    public async Task CheckFitAsync_ShouldReadSharedDayUsageWithoutCharging_WhenManualSlotSpends()
    {
        var token = fixture.CancellationToken;
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(token);
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, token);
        var resolver = new FakeResolver(environmentId);
        var cycleStore = new EfMarketCategoryInstrumentCycleStore(context, resolver);
        var budget = new EfMarketCategoryInstrumentRequestBudget(cycleStore, TimeProvider.System);
        var now = DateTimeOffset.UtcNow;
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var check = new MarketCategoryInstrumentRequestBudgetContext(day, 1, Guid.NewGuid(), 1);
        const BrokerEnvironmentKind environment = BrokerEnvironmentKind.Demo;

        Assert.Equal(MarketCategoryInstrumentFailureCategory.ScheduleClosed,
            await budget.CheckFitAsync(environment, check with { ScheduleWindowEndUtc = now }, 2, 2, token));
        Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceUnavailable,
            await budget.CheckFitAsync(environment, check, 2, 2, token));
        var settings = await context.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == environmentId, token);
        settings.ApprovedNonTradingDailyRequestAllowance = 0;
        await context.SaveChangesAsync(token);
        Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceZero,
            await budget.CheckFitAsync(environment, check, 2, 2, token));
        settings.ApprovedNonTradingDailyRequestAllowance = 1;
        await context.SaveChangesAsync(token);
        Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceTooSmall,
            await budget.CheckFitAsync(environment, check, 2, 2, token));

        settings.ApprovedNonTradingDailyRequestAllowance = 4;
        await context.SaveChangesAsync(token);
        Assert.Null(await budget.CheckFitAsync(environment, check, 4, 4, token));
        Assert.Empty(await context.InstrumentCollectionCycleStates.ToListAsync(token));
        Assert.True(await cycleStore.TryConsumeManualRequestBudgetAsync(environment, day, 0, 1, now, now.AddMinutes(5), 3, token));
        Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceExceeded,
            await budget.CheckFitAsync(environment, check, 4, 2, token));
        Assert.Null(await budget.CheckFitAsync(environment, check, 4, 1, token));
        Assert.Null(await budget.CheckFitAsync(environment, check with { TradingDay = day.AddDays(1) }, 4, 4, token));
        Assert.Equal(3, (await context.InstrumentCollectionCycleStates.SingleAsync(token)).UsedRequestBudget);
    }

    /// <summary>
    /// First-load WI2 Task 2.2: a budget-only debit through the shared manual accounting
    /// path must count against the allowance without hiding the single due slot.
    /// A real scheduled attempt then takes priority, even after releasing its lease for setup.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ShouldReportDueUntilAttemptStarts_WhenOnlyBudgetHasBeenCharged()
    {
        var token = fixture.CancellationToken;
        var now = new DateTimeOffset(2026, 9, 28, 10, 0, 0, TimeSpan.Zero);
        var day = new DateOnly(2026, 9, 28);
        var nextOpening = new DateTimeOffset(2026, 9, 29, 9, 0, 0, TimeSpan.Zero);
        var windowEnd = new DateTimeOffset(2026, 9, 28, 17, 0, 0, TimeSpan.Zero);
        var timeProvider = new SequenceTimeProvider(now);
        const BrokerEnvironmentKind environment = BrokerEnvironmentKind.Demo;

        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync(token);
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, token);
        var resolver = new FakeResolver(environmentId, canAccessMarketData: true);
        var settings = await context.InstrumentCollectionSettings.SingleAsync(item => item.BrokerEnvironmentId == environmentId, token);
        Assert.Equal(1, settings.CurrentUpdatesPerDay);
        settings.ApprovedNonTradingDailyRequestAllowance = 4;
        await context.SaveChangesAsync(token);

        await using var readContext = fixture.CreateDbContext();
        using var protection = PlatformConfigurationIntegrationTestHelpers.CreateDataProtectionProvider();
        var configuration = new PlatformConfigurationService(PlatformConfigurationIntegrationTestHelpers.CreateConfigurationStore(
            readContext, PlatformConfigurationIntegrationTestHelpers.CreateConfiguration(), protection.Provider));
        var schedule = await configuration.ReadTradingScheduleAsync(token);
        var revision = MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(schedule);
        var store = new EfMarketCategoryInstrumentCycleStore(context, resolver, timeProvider);
        var clock = new TimeProviderMarketCategoryInstrumentClock(timeProvider);
        var gate = new TradingScheduleGate();
        var handler = new GetMarketCategoryInstrumentStatusHandler(
            resolver, configuration, new EfMarketCategoryInstrumentFrequencyStore(readContext, resolver),
            new EfMarketCategoryInstrumentCycleStore(readContext, resolver, timeProvider),
            new EfMarketCategoryInstrumentStatusReader(readContext, resolver), gate, new(gate, clock), clock);

        Assert.True(await store.TryConsumeManualRequestBudgetAsync(environment, day, 0, revision, now, windowEnd, 2, token));
        var saved = await readContext.InstrumentCollectionCycleStates.AsNoTracking().SingleAsync(token);
        Assert.Equal("Pending", saved.Outcome);
        Assert.Equal(0L, saved.LeaseFence);

        var due = await handler.HandleAsync(new(), token);
        var dueStatus = Assert.IsType<MarketCategoryInstrumentCollectionStatus>(due.CollectionStatus);
        Assert.True(due.IsDue);
        Assert.Equal(0, due.CurrentSlot);
        Assert.Equal(now, due.NextWakeUpUtc);
        Assert.Null(dueStatus.LastCompletedSlot);
        Assert.Null(dueStatus.CycleOutcome);
        Assert.Equal(2, dueStatus.UsedRequestBudget);
        Assert.Equal(4, dueStatus.ApprovedDailyRequestAllowance);

        var owner = Guid.NewGuid();
        var fence = Assert.IsType<long>(await store.TryAcquireLeaseAsync(
            environment, day, 0, revision, owner, now, TimeSpan.FromMinutes(2), token, windowEnd));
        var running = await handler.HandleAsync(new(), token);
        Assert.False(running.IsDue);
        Assert.Equal(nextOpening, running.NextWakeUpUtc);
        Assert.Equal("Running", running.CollectionStatus?.CycleOutcome);

        Assert.True(await store.TryBeginCategoryPrerequisiteAsync(environment, day, 0, owner, fence, now, token, windowEnd));
        Assert.True(await store.CompleteCategoryPrerequisiteAsync(
            environment, day, 0, owner, fence, now, false, "MissingCredentials", token, windowEnd));
        var pending = await handler.HandleAsync(new(), token);
        var pendingStatus = Assert.IsType<MarketCategoryInstrumentCollectionStatus>(pending.CollectionStatus);
        Assert.False(pending.IsDue);
        Assert.Equal(nextOpening, pending.NextWakeUpUtc);
        Assert.Equal("Pending", pendingStatus.CycleOutcome);
        Assert.Equal("MissingCredentials", pendingStatus.SafeCategoryFailure);
        Assert.Equal(2, pendingStatus.UsedRequestBudget);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Items 2 and 3.
    /// Verifies: an explicit provider response with page 0, one page, and zero results publishes a complete empty snapshot.
    /// Expected: a fresh reader sees a versioned empty page and the retained run has zero observations.
    /// Why: a genuinely empty category must be distinguishable from one that was never collected.
    /// WI1: neither preview nor reconciliation may enqueue a category with this saved result.
    /// </summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPublishEmptySnapshot_WhenProviderReportsCompleteEmptyPage()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(context, resolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var lease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, day, 0);

        var saved = await new EfMarketCategoryInstrumentSnapshotStore(context, resolver)
            .SaveCompleteAsync(
                Collection("CAT"),
                Provenance("CAT", day, 0, Guid.NewGuid(), 0, lease.Owner, lease.Fence),
                fixture.CancellationToken);

        Assert.Empty(saved.Instruments);
        await using var verificationContext = fixture.CreateDbContext();
        var page = await new EfMarketCategoryInstrumentSnapshotStore(verificationContext, resolver)
            .ReadPageAsync(new(BrokerEnvironmentKind.Demo, "CAT", saved.SnapshotVersion, null, 50), fixture.CancellationToken);
        Assert.NotNull(page);
        Assert.Empty(page.Instruments);
        Assert.Null(page.NextEpic);
        var run = await verificationContext.MarketCategoryInstrumentCollectionRuns.SingleAsync();
        Assert.Equal(0, run.ProviderTotalResults);
        Assert.Equal(1, run.PageCount);
        Assert.Empty(await verificationContext.MarketCategoryInstrumentObservations.ToListAsync());
        var requests = new EfMarketCategoryInstrumentCollectionRequestStore(verificationContext, resolver);
        Assert.Null(await requests.EnqueuePreviewAsync(environmentId, BrokerEnvironmentKind.Demo, "CAT", "operator", fixture.CancellationToken));
        verificationContext.MarketCategoryInterests.Add(new MarketCategoryInterestEntity
        {
            BrokerEnvironmentId = environmentId, CategoryCode = "CAT", SelectedAtUtc = DateTimeOffset.UtcNow
        });
        await verificationContext.SaveChangesAsync(fixture.CancellationToken);
        Assert.Equal(0, await requests.ReconcileAsync(environmentId, BrokerEnvironmentKind.Demo, fixture.CancellationToken));
        Assert.Empty(await verificationContext.MarketCategoryInstrumentCollectionRequests.ToListAsync());
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies page reads reject a replacement that commits between the version lookup and instrument query.</summary>
    [Fact]
    public async Task ReadPageAsync_ShouldRejectMixedVersions_WhenSnapshotChangesBetweenQueries()
    {
        await fixture.ResetDatabaseAsync();
        await using var setupContext = fixture.CreateDbContext();
        await setupContext.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(setupContext, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(setupContext, resolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);

        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var initialLease = await PrepareCycleAsync(setupContext, resolver, BrokerEnvironmentKind.Demo, day, 0);
        var initialSnapshot = await new EfMarketCategoryInstrumentSnapshotStore(setupContext, resolver)
            .SaveCompleteAsync(
                Collection("CAT", Instrument("EPIC-A"), Instrument("EPIC-B")),
                Provenance("CAT", day, 0, Guid.NewGuid(), 2, initialLease.Owner, initialLease.Fence),
                fixture.CancellationToken);

        var replacementCommitted = false;
        var interceptor = new SnapshotReplacementBeforeInstrumentQueryInterceptor(async cancellationToken =>
        {
            await using var replacementContext = fixture.CreateDbContext();
            var replacementLease = await PrepareCycleAsync(replacementContext, resolver, BrokerEnvironmentKind.Demo, day, 1);
            await new EfMarketCategoryInstrumentSnapshotStore(replacementContext, resolver).SaveCompleteAsync(
                Collection("CAT", Instrument("EPIC-A"), Instrument("EPIC-C")),
                Provenance("CAT", day, 1, Guid.NewGuid(), 2, replacementLease.Owner, replacementLease.Fence),
                cancellationToken);
            replacementCommitted = true;
        });
        await using var readContext = fixture.CreateDbContext(interceptor);
        var reader = new EfMarketCategoryInstrumentSnapshotStore(readContext, resolver);

        var page = await reader.ReadPageAsync(
            new(BrokerEnvironmentKind.Demo, "CAT", initialSnapshot.SnapshotVersion, null, 1),
            fixture.CancellationToken);

        Assert.True(replacementCommitted);
        Assert.Null(page);
        await using var verificationContext = fixture.CreateDbContext();
        var replacementPage = await new EfMarketCategoryInstrumentSnapshotStore(verificationContext, resolver)
            .ReadPageAsync(new(BrokerEnvironmentKind.Demo, "CAT", initialSnapshot.SnapshotVersion + 1, null, 10), fixture.CancellationToken);
        Assert.Equal(["EPIC-A", "EPIC-C"], replacementPage!.Instruments.Select(item => item.Epic));
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies a failed SQL commit leaves the previous projection intact and a later successful replacement retains immutable history after the category is removed.</summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldRollbackProjectionAndRetainHistory_WhenPersistenceFailsAndCategoryIsRemoved()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        var categoryStore = new EfMarketCategorySnapshotStore(context, resolver);
        await categoryStore.ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var snapshotWriter = new EfMarketCategoryInstrumentSnapshotStore(context, resolver);
        var firstDay = new DateOnly(2026, 9, 24);
        var firstLease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, firstDay, 0);
        await snapshotWriter.SaveCompleteAsync(
            Collection("CAT", Instrument("KEEP")),
            Provenance("CAT", firstDay, 0, Guid.NewGuid(), 1, firstLease.Owner, firstLease.Fence),
            fixture.CancellationToken);

        var invalidDecimalCollection = Collection("CAT", Instrument("BAD") with { Bid = 9_999_999_999_999_999_999m });
        var failedDay = new DateOnly(2026, 9, 25);
        var failedLease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, failedDay, 0);
        await Assert.ThrowsAsync<DbUpdateException>(() => snapshotWriter.SaveCompleteAsync(
            invalidDecimalCollection,
            Provenance("CAT", failedDay, 0, Guid.NewGuid(), 1, failedLease.Owner, failedLease.Fence),
            fixture.CancellationToken));

        await using (var afterFailure = fixture.CreateDbContext())
        {
            Assert.Equal(["KEEP"], await afterFailure.MarketCategoryInstruments.Select(item => item.Epic).ToArrayAsync());
            Assert.Equal(1, await afterFailure.MarketCategoryInstrumentCollectionRuns.CountAsync());
        }

        await using var categoryDiffContext = fixture.CreateDbContext();
        await new EfMarketCategorySnapshotStore(categoryDiffContext, resolver)
            .ReplaceAsync(CategorySnapshot("OTHER"), fixture.CancellationToken);
        await using var afterRemoval = fixture.CreateDbContext();
        Assert.Empty(await afterRemoval.MarketCategoryInstruments.ToListAsync());
        Assert.Equal(1, await afterRemoval.MarketCategoryInstrumentCollectionRuns.CountAsync());
        Assert.Equal(1, await afterRemoval.MarketCategoryInstrumentObservations.CountAsync());
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies serialized writers cannot publish a duplicate successful environment/category/day/slot run, preventing restart or replica races from duplicating observations.</summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldPublishOnlyOneRun_WhenTwoWritersRaceForTheSameSlot()
    {
        await fixture.ResetDatabaseAsync();
        await using (var context = fixture.CreateDbContext())
        {
            await context.Database.MigrateAsync();
            var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
            await new EfMarketCategorySnapshotStore(context, new FakeResolver(environmentId))
                .ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        }

        var runId = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        PreparedCycle lease;
        await using (var prepareContext = fixture.CreateDbContext())
        {
            var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(prepareContext, fixture.CancellationToken);
            var resolver = new FakeResolver(environmentId);
            lease = await PrepareCycleAsync(prepareContext, resolver, BrokerEnvironmentKind.Demo, day, 0);
        }
        var provenance = Provenance("CAT", day, 0, runId, 1, lease.Owner, lease.Fence);
        var collection = Collection("CAT", Instrument("RACE"));
        async Task<Exception?> TrySaveAsync()
        {
            await using var context = fixture.CreateDbContext();
            var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
            try
            {
                await new EfMarketCategoryInstrumentSnapshotStore(context, new FakeResolver(environmentId))
                    .SaveCompleteAsync(collection, provenance, fixture.CancellationToken);
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        var results = await Task.WhenAll(Task.Run(TrySaveAsync), Task.Run(TrySaveAsync));
        if (!results.Any(item => item is null))
        {
            throw new AggregateException(results.OfType<Exception>());
        }

        Assert.Single(results, item => item is null);
        await using var verificationContext = fixture.CreateDbContext();
        Assert.Equal(1, await verificationContext.MarketCategoryInstrumentCollectionRuns.CountAsync());
        Assert.Equal(1, await verificationContext.MarketCategoryInstrumentObservations.CountAsync());
    }

    /// <summary>Trace: Market Category Instruments Work Item 2. Verifies expired leases advance the fence, slot reservations are idempotent, category retries are bounded, and multiple slots share one atomic trading-day budget.</summary>
    [Fact]
    public async Task TryReserveCategoryAttemptAsync_ShouldFenceAndBoundRetries_WhenLeaseExpires()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var store = new EfMarketCategoryInstrumentCycleStore(context, new FakeResolver(environmentId));
        var now = new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);
        var day = new DateOnly(2026, 9, 24);
        var firstOwner = Guid.NewGuid();
        var secondOwner = Guid.NewGuid();
        var firstFence = await store.TryAcquireLeaseAsync(BrokerEnvironmentKind.Demo, day, 0, 7, firstOwner, now, TimeSpan.FromSeconds(10), fixture.CancellationToken);
        Assert.NotNull(firstFence);
        Assert.Null(await store.TryAcquireLeaseAsync(BrokerEnvironmentKind.Demo, day, 0, 7, secondOwner, now.AddSeconds(1), TimeSpan.FromSeconds(10), fixture.CancellationToken));
        var secondFence = await store.TryAcquireLeaseAsync(BrokerEnvironmentKind.Demo, day, 0, 7, secondOwner, now.AddSeconds(11), TimeSpan.FromSeconds(10), fixture.CancellationToken);
        Assert.Equal(2, secondFence);

        var settings = await context.InstrumentCollectionSettings.SingleAsync();
        settings.ApprovedNonTradingDailyRequestAllowance = 3;
        await context.SaveChangesAsync(fixture.CancellationToken);
        Assert.True(await store.TryConsumeRequestBudgetAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence!.Value, now.AddSeconds(12), 2, fixture.CancellationToken));
        var otherSlotOwner = Guid.NewGuid();
        var otherSlotFence = await store.TryAcquireLeaseAsync(BrokerEnvironmentKind.Demo, day, 1, 7, otherSlotOwner, now.AddSeconds(12), TimeSpan.FromSeconds(10), fixture.CancellationToken);
        Assert.NotNull(otherSlotFence);
        Assert.False(await store.TryConsumeRequestBudgetAsync(BrokerEnvironmentKind.Demo, day, 1, otherSlotOwner, otherSlotFence!.Value, now.AddSeconds(13), 2, fixture.CancellationToken));

        Assert.True(await store.TryBeginCategoryPrerequisiteAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.False(await store.TryBeginCategoryPrerequisiteAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.True(await store.CompleteCategoryPrerequisiteAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), false, "ProviderUnavailable", fixture.CancellationToken));
        await using (var verificationContext = fixture.CreateDbContext())
        {
            var failedCycle = await verificationContext.InstrumentCollectionCycleStates.SingleAsync(
                item => item.TradingDay == day && item.ScheduledSlot == 0,
                fixture.CancellationToken);
            Assert.Equal("ProviderUnavailable", failedCycle.CategoryPrerequisiteSafeError);
        }

        Assert.True(await store.TryBeginCategoryPrerequisiteAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.True(await store.CompleteCategoryPrerequisiteAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), true, null, fixture.CancellationToken));
        Assert.True(await store.TryReserveCategoryAttemptAsync(BrokerEnvironmentKind.Demo, day, 0, "CAT", secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.True(await store.CompleteCategoryAttemptAsync(BrokerEnvironmentKind.Demo, day, 0, "CAT", secondOwner, secondFence.Value, now.AddSeconds(13), false, "ProviderUnavailable", fixture.CancellationToken));
        Assert.True(await store.TryReserveCategoryAttemptAsync(BrokerEnvironmentKind.Demo, day, 0, "CAT", secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.True(await store.CompleteCategoryAttemptAsync(BrokerEnvironmentKind.Demo, day, 0, "CAT", secondOwner, secondFence.Value, now.AddSeconds(13), true, null, fixture.CancellationToken));
        Assert.False(await store.TryReserveCategoryAttemptAsync(BrokerEnvironmentKind.Demo, day, 0, "CAT", secondOwner, secondFence.Value, now.AddSeconds(13), fixture.CancellationToken));
        Assert.True(await store.CompleteCycleAsync(BrokerEnvironmentKind.Demo, day, 0, secondOwner, secondFence.Value, now.AddSeconds(13), "Completed", fixture.CancellationToken));
    }

    // First-load WI2: a late setup denial releases the scheduled slot without losing charged usage or attempt fencing.
    [Fact]
    public async Task CompleteCategoryPrerequisiteAsync_ShouldReleaseUnobservedSlot_WhenSetupChanges()
    {
        await fixture.ResetDatabaseAsync();
        var cancellationToken = fixture.CancellationToken;
        var environment = BrokerEnvironmentKind.Demo;
        var now = new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);
        var day = new DateOnly(2026, 9, 24);
        var owner = Guid.NewGuid();
        var leaseDuration = TimeSpan.FromMinutes(2);
        Guid environmentId;
        long fence;
        await using (var context = fixture.CreateDbContext())
        {
            await context.Database.MigrateAsync(cancellationToken);
            environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, cancellationToken);
            var store = new EfMarketCategoryInstrumentCycleStore(context, new FakeResolver(environmentId));
            fence = Assert.IsType<long>(await store.TryAcquireLeaseAsync(environment, day, 0, 7, owner, now, leaseDuration, cancellationToken));
            Assert.True(await store.TryBeginCategoryPrerequisiteAsync(environment, day, 0, owner, fence, now, cancellationToken));

            var settings = await context.InstrumentCollectionSettings.SingleAsync(cancellationToken);
            settings.ApprovedNonTradingDailyRequestAllowance = null;
            await context.SaveChangesAsync(cancellationToken);
            Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceUnavailable,
                await store.ReserveCycleBudgetAsync(environment, day, 0, owner, fence, now, 1, cancellationToken));
            settings.ApprovedNonTradingDailyRequestAllowance = 1;
            await context.SaveChangesAsync(cancellationToken);
            Assert.Null(await store.ReserveCycleBudgetAsync(environment, day, 0, owner, fence, now, 1, cancellationToken));
            Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceExceeded,
                await store.ReserveCycleBudgetAsync(environment, day, 0, owner, fence, now, 1, cancellationToken));
            settings.ApprovedNonTradingDailyRequestAllowance = 0;
            await context.SaveChangesAsync(cancellationToken);
            Assert.Equal(MarketCategoryInstrumentFailureCategory.AllowanceZero,
                await store.ReserveCycleBudgetAsync(environment, day, 0, owner, fence, now, 1, cancellationToken));
            Assert.True(await store.CompleteCategoryPrerequisiteAsync(
                environment, day, 0, owner, fence, now, false, "AllowanceZero", cancellationToken));
        }

        await using var retryContext = fixture.CreateDbContext();
        var retryStore = new EfMarketCategoryInstrumentCycleStore(retryContext, new FakeResolver(environmentId));
        var saved = await retryContext.InstrumentCollectionCycleStates.AsNoTracking().SingleAsync(cancellationToken);
        Assert.Equal("Pending", saved.Outcome);
        Assert.Equal("Pending", saved.CategoryPrerequisite);
        Assert.Equal("AllowanceZero", saved.CategoryPrerequisiteSafeError);
        Assert.Equal(1, saved.CategoryPrerequisiteAttempts);
        Assert.Equal(1, saved.UsedRequestBudget);
        Assert.Null(saved.LeaseOwner);
        Assert.Null(await retryStore.GetLatestProgressAsync(environment, cancellationToken));

        var retryOwner = Guid.NewGuid();
        var retryTime = now.AddSeconds(30);
        var retryFence = Assert.IsType<long>(await retryStore.TryAcquireLeaseAsync(
            environment, day, 0, 7, retryOwner, retryTime, leaseDuration, cancellationToken));
        Assert.True(retryFence > fence);
        Assert.Null(await retryStore.TryAcquireLeaseAsync(
            environment, day, 0, 7, Guid.NewGuid(), retryTime, leaseDuration, cancellationToken));
        Assert.False(await retryStore.CompleteCategoryPrerequisiteAsync(
            environment, day, 0, owner, fence, retryTime, true, null, cancellationToken));
        Assert.True(await retryStore.TryBeginCategoryPrerequisiteAsync(environment, day, 0, retryOwner, retryFence, retryTime, cancellationToken));
        Assert.Equal(2, (await retryContext.InstrumentCollectionCycleStates.AsNoTracking().SingleAsync(cancellationToken)).CategoryPrerequisiteAttempts);
    }

    /// <summary>Trace: Market Category Instruments Work Item 4. Verifies a lease remains exclusive across independent SQL contexts and advances its fencing token after expiration, covering process restart and replica contention.</summary>
    [Fact]
    public async Task TryAcquireLeaseAsync_ShouldCoordinateAcrossFreshContexts_WhenAnotherReplicaOwnsSlot()
    {
        await fixture.ResetDatabaseAsync();
        Guid environmentId;
        var now = new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);
        var day = new DateOnly(2026, 9, 24);
        var originalOwner = Guid.NewGuid();
        await using (var firstContext = fixture.CreateDbContext())
        {
            await firstContext.Database.MigrateAsync();
            environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(firstContext, fixture.CancellationToken);
            var firstStore = new EfMarketCategoryInstrumentCycleStore(firstContext, new FakeResolver(environmentId));
            Assert.Equal(
                1L,
                await firstStore.TryAcquireLeaseAsync(
                    BrokerEnvironmentKind.Demo,
                    day,
                    0,
                    1,
                    originalOwner,
                    now,
                    TimeSpan.FromSeconds(10),
                    fixture.CancellationToken));
        }

        var replicaOwner = Guid.NewGuid();
        await using (var replicaContext = fixture.CreateDbContext())
        {
            var replicaStore = new EfMarketCategoryInstrumentCycleStore(replicaContext, new FakeResolver(environmentId));
            Assert.Null(await replicaStore.TryAcquireLeaseAsync(
                BrokerEnvironmentKind.Demo,
                day,
                0,
                1,
                replicaOwner,
                now.AddSeconds(1),
                TimeSpan.FromSeconds(10),
                fixture.CancellationToken));
        }

        await using var restartedContext = fixture.CreateDbContext();
        var restartedStore = new EfMarketCategoryInstrumentCycleStore(restartedContext, new FakeResolver(environmentId));
        Assert.Equal(
            2L,
            await restartedStore.TryAcquireLeaseAsync(
                BrokerEnvironmentKind.Demo,
                day,
                0,
                1,
                replicaOwner,
                now.AddSeconds(11),
                TimeSpan.FromSeconds(10),
                fixture.CancellationToken));
    }

    /// <summary>Trace: Market Category Instruments Work Item 4. Verifies the transactional publisher rolls back all snapshot, run, and observation writes when the schedule closes during SQL publication.</summary>
    [Fact]
    public async Task SaveCompleteAsync_ShouldRollback_WhenScheduleClosesBeforeCommit()
    {
        await fixture.ResetDatabaseAsync();
        await using var context = fixture.CreateDbContext();
        await context.Database.MigrateAsync();
        var environmentId = await SqlServerDatabaseFixture.GetIgDemoBrokerEnvironmentIdAsync(context, fixture.CancellationToken);
        var resolver = new FakeResolver(environmentId);
        await new EfMarketCategorySnapshotStore(context, resolver).ReplaceAsync(CategorySnapshot("CAT"), fixture.CancellationToken);
        var day = new DateOnly(2026, 9, 24);
        var lease = await PrepareCycleAsync(context, resolver, BrokerEnvironmentKind.Demo, day, 0);
        var startUtc = DateTimeOffset.UtcNow;
        var windowEndUtc = startUtc.AddSeconds(2);
        var provenance = Provenance("CAT", day, 0, Guid.NewGuid(), 1, lease.Owner, lease.Fence) with
        {
            RetrievedAtUtc = startUtc,
            ScheduleWindowEndUtc = windowEndUtc
        };
        var clock = new SequenceTimeProvider(startUtc, startUtc.AddSeconds(1), windowEndUtc.AddMilliseconds(1));
        var store = new EfMarketCategoryInstrumentSnapshotStore(context, resolver, clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCompleteAsync(
            Collection("CAT", Instrument("AFTER-CLOSE")),
            provenance,
            fixture.CancellationToken));

        await using var verificationContext = fixture.CreateDbContext();
        Assert.Empty(await verificationContext.MarketCategoryInstruments
            .Where(item => item.BrokerEnvironmentId == environmentId)
            .ToListAsync());
        Assert.Empty(await verificationContext.MarketCategoryInstrumentCollectionRuns.ToListAsync());
        Assert.Empty(await verificationContext.MarketCategoryInstrumentObservations.ToListAsync());
    }

    private static MarketCategorySnapshot CategorySnapshot(params string[] codes) =>
        new(codes.Select(code => new MarketCategory(code, false)).ToArray(), new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero));

    private static MarketCategoryInstrumentCollection Collection(string categoryCode, params MarketCategoryInstrument[] values) =>
        CollectionFor(categoryCode, BrokerEnvironmentKind.Demo, values);

    private static MarketCategoryInstrumentCollection CollectionFor(
        string categoryCode,
        BrokerEnvironmentKind environment,
        params MarketCategoryInstrument[] values) =>
        new(environment, categoryCode, new(50, [0], 1, values.Length), values);

    private static MarketCategoryInstrumentRunProvenance Provenance(
        string categoryCode,
        DateOnly day,
        int slot,
        Guid runId,
        int resultCount,
        Guid leaseOwner,
        long leaseFence,
        BrokerEnvironmentKind environment = BrokerEnvironmentKind.Demo,
        string endpointProfile = "IgDemo") =>
        new(runId, environment, endpointProfile, categoryCode, 1, day, slot, 1,
            DateTimeOffset.UtcNow,
            new(50, [0], 1, resultCount),
            new(MarketCategoryInstrumentDataQualityStatus.CompleteValidated, resultCount, 0),
            leaseOwner,
            leaseFence);

    private static async Task<PreparedCycle> PrepareCycleAsync(
        PlatformDbContext context,
        FakeResolver resolver,
        BrokerEnvironmentKind environment,
        DateOnly day,
        int slot)
    {
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid();
        var cycles = new EfMarketCategoryInstrumentCycleStore(context, resolver);
        var fence = await cycles.TryAcquireLeaseAsync(environment, day, slot, 1, owner, now, TimeSpan.FromHours(8), CancellationToken.None);
        Assert.NotNull(fence);
        Assert.True(await cycles.TryBeginCategoryPrerequisiteAsync(environment, day, slot, owner, fence.Value, now, CancellationToken.None));
        Assert.True(await cycles.CompleteCategoryPrerequisiteAsync(environment, day, slot, owner, fence.Value, now, true, null, CancellationToken.None));
        Assert.True(await cycles.TryReserveCategoryAttemptAsync(environment, day, slot, "CAT", owner, fence.Value, now, CancellationToken.None));
        return new(owner, fence.Value);
    }

    private static MarketCategoryInstrument Instrument(string epic) =>
        new(epic, "Instrument", "INDEX", "Underlying", "-", 1m, true, 1m, 1_800_000_000_000,
            "TRADEABLE", 0, 100m, 101m, 102m, 99m, 1m, 1m, "12:00:00", 1);

    private sealed class FakeResolver(
        Guid environmentId, string kind = "Demo", string endpointProfile = "IgDemo", bool canAccessMarketData = false)
        : IAppliedBrokerEnvironmentContextResolver
    {
        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(
                new(environmentId, "IG", kind, "Active", "Available", endpointProfile, true, canAccessMarketData));

        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid requestedBrokerEnvironmentId, CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(
                new(requestedBrokerEnvironmentId, "IG", kind, "Active", "Available", endpointProfile, true, canAccessMarketData));
    }

    private sealed class SequenceTimeProvider(params DateTimeOffset[] times) : TimeProvider
    {
        private int index;

        public override DateTimeOffset GetUtcNow()
        {
            var current = Interlocked.Increment(ref index) - 1;
            return times[Math.Min(current, times.Length - 1)];
        }
    }

    private sealed class SnapshotReplacementBeforeInstrumentQueryInterceptor(
        Func<CancellationToken, Task> replaceSnapshot) : DbCommandInterceptor
    {
        private bool replaced;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!replaced
                && command.CommandText.Contains("[MarketCategoryInstruments]", StringComparison.Ordinal))
            {
                replaced = true;
                await replaceSnapshot(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
    }

    private sealed record PreparedCycle(Guid Owner, long Fence);
}
