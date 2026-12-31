using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.UnitTests.Features.MarketCategoryInstruments;

public sealed class MarketCategoryInstrumentCycleCoordinatorTests
{
    /// <summary>
    /// Trace: Market Category Instruments Work Item 1, step 4 and Work Item 4, step 2.
    /// Verifies: an exhausted category failure does not prevent a later selected category from collecting, and failed data never replaces its last-good snapshot.
    /// Expected: category A retains its prior value, category B is published, and the cycle completes with one category failure.
    /// Why: category outcomes must be independent so one provider failure cannot erase valid saved data or starve other selections.
    /// </summary>
    [Fact]
    public async Task ExecuteDueCycleAsync_ShouldContinueAndPreserveLastGoodSnapshot_WhenOneCategoryFails()
    {
        var harness = new CycleHarness();
        harness.SeedSnapshot("A", "OLD-A");
        harness.ConfigureFailureForFirstSelectedCategory();

        await harness.ExecuteAsync(CancellationToken.None);

        Assert.Equal("CompletedWithCategoryFailures", harness.Status);
        Assert.Equal(1, harness.CompletedCategories);
        Assert.Equal(1, harness.FailedCategories);
        Assert.Equal(3, harness.CategoryAttemptCount("A"));
        Assert.Equal(1, harness.CategoryAttemptCount("B"));
        Assert.Equal("OLD-A", harness.SnapshotEpic("A"));
        Assert.Equal("B-EPIC", harness.SnapshotEpic("B"));
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 1, step 4 and Work Item 4, step 3.
    /// Verifies: a schedule-close cancellation during a provider request prevents provider-derived SQL publication.
    /// Expected: the last-good snapshot remains unchanged and no instrument write is recorded after the injected clock reaches the window end.
    /// Why: schedule close is a hard boundary; a late response must not publish even when the provider returns complete data.
    /// </summary>
    [Fact]
    public async Task ExecuteDueCycleAsync_ShouldNotPublishProviderData_WhenWindowClosesDuringCollection()
    {
        var harness = new CycleHarness();
        harness.SeedSnapshot("B", "PRIOR-B");
        harness.ConfigureCloseDuringCollection();

        await harness.ExecuteAsync(CancellationToken.None);

        Assert.Equal("ScheduleClosed", harness.Status);
        Assert.Equal("Skipped", harness.CycleOutcome);
        Assert.Equal(0, harness.CompletedCategories);
        Assert.Equal(2, harness.FailedCategories);
        Assert.Equal("PRIOR-B", harness.SnapshotEpic("B"));
        Assert.Equal(0, harness.PublishedCategories);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 1, step 4 and Work Item 4, step 3.
    /// Verifies: host shutdown cancellation flows through the current gateway operation and does not publish its incomplete result.
    /// Expected: the collection command is cancelled and the prior saved snapshot is not replaced.
    /// Why: shutdown must stop provider work safely without turning an interrupted collection into a successful observation.
    /// </summary>
    [Fact]
    public async Task ExecuteDueCycleAsync_ShouldPropagateShutdownCancellation_WithoutPublishing()
    {
        var harness = new CycleHarness();
        harness.SeedSnapshot("B", "PRIOR-B");
        var started = harness.ConfigureBlockingCollection();
        using var stopping = new CancellationTokenSource();
        var execution = harness.ExecuteAsync(stopping.Token);
        await started.WaitAsync(TimeSpan.FromSeconds(5));
        stopping.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.Equal("PRIOR-B", harness.SnapshotEpic("B"));
        Assert.Equal(0, harness.PublishedCategories);
    }

    [Fact]
    public async Task ExecuteDueCycleAsync_LeavesContendedCategoryPendingAndCollectsOtherCategories()
    {
        var harness = new CycleHarness();
        harness.ConfigureContentionForFirstSelectedCategory();

        await harness.ExecuteAsync(CancellationToken.None);

        Assert.Equal("CategoryClaimPending", harness.Status);
        Assert.Equal("Pending", harness.CycleOutcome);
        Assert.Equal(0, harness.CategoryAttemptCount("A"));
        Assert.Equal(0, harness.FailedCategories);
        Assert.Equal(1, harness.CompletedCategories);
        Assert.Equal("B-EPIC", harness.SnapshotEpic("B"));
    }

    // WI2: stable setup pauses spend no attempts, and saving setup permits just one run of the same slot.
    [Theory]
    [InlineData(false, 20, "MissingCredentials")]
    [InlineData(true, null, "AllowanceUnavailable")]
    [InlineData(true, 0, "AllowanceZero")]
    public async Task ExecuteDueCycleAsync_ShouldResumeSameSlotOnce_WhenSetupBecomesValid(
        bool credentialsReady, int? allowance, string reason)
    {
        var harness = new CycleHarness();
        harness.ConfigureSetup(credentialsReady, allowance);

        for (var tick = 0; tick < 4; tick++)
        {
            await harness.ExecuteAsync(CancellationToken.None);
            Assert.Equal($"WaitingForSetup:{reason}", harness.Status);
            Assert.Equal(harness.Now.AddSeconds(30), harness.NextWakeUpUtc);
            Assert.Null(harness.CycleOutcome);
            harness.AdvanceTo(harness.NextWakeUpUtc);
        }

        Assert.Equal(0, harness.PrerequisiteAttempts);
        Assert.Equal(0, harness.CatalogueCalls);
        harness.ConfigureSetup(true, 20);

        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("Completed", harness.CycleOutcome);
        Assert.Equal(2, harness.PublishedCategories);
        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("SlotAlreadyObserved", harness.Status);
        Assert.Equal(1, harness.PrerequisiteAttempts);
        Assert.Equal(1, harness.CatalogueCalls);
        Assert.Equal(2, harness.PublishedCategories);
    }

    // WI2: true environment conflicts and ordinary spent allowance are not missing setup.
    [Theory]
    [InlineData(MarketCategoriesFailureCategory.UnsupportedEnvironment, "Conflict")]
    [InlineData(MarketCategoriesFailureCategory.AllowanceExceeded, "BudgetExhausted")]
    public async Task ExecuteDueCycleAsync_ShouldNotReopenSlot_WhenFailureIsNotMissingSetup(
        MarketCategoriesFailureCategory category, string safeReason)
    {
        var harness = new CycleHarness();
        harness.ConfigureCatalogueFailure(category);

        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("CategoryPrerequisiteFailed", harness.Status);
        Assert.Equal("Failed", harness.CycleOutcome);
        Assert.Equal(safeReason, harness.PrerequisiteError);
        Assert.Equal(new DateTimeOffset(2026, 9, 29, 9, 0, 0, TimeSpan.Zero), harness.NextWakeUpUtc);
        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("SlotAlreadyObserved", harness.Status);
        Assert.Equal(1, harness.CatalogueCalls);
        Assert.Equal(0, harness.PublishedCategories);
    }

    // WI2: a setup change between preflight and the guarded call retains the cause and can resume.
    [Theory]
    [InlineData("MissingCredentials")]
    [InlineData("AllowanceUnavailable")]
    [InlineData("AllowanceZero")]
    public async Task ExecuteDueCycleAsync_ShouldRecordPending_WhenSetupChangesAfterPreflight(string reason)
    {
        var harness = new CycleHarness();
        harness.ConfigureLateSetupFailure(reason);
        await harness.ExecuteAsync(CancellationToken.None);

        Assert.Equal($"WaitingForSetup:{reason}", harness.Status);
        Assert.Equal("Pending", harness.CycleOutcome);
        Assert.Equal(reason, harness.PrerequisiteError);
        Assert.Equal(1, harness.PrerequisiteAttempts);
        Assert.Equal(0, harness.PublishedCategories);

        harness.AdvanceTo(harness.NextWakeUpUtc);
        harness.ClearCatalogueFailure();
        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("Completed", harness.CycleOutcome);
        Assert.Equal(2, harness.PrerequisiteAttempts);
        Assert.Equal(2, harness.CatalogueCalls);
    }

    // WI2: a setup wait does not reset attempts or give transient failures more than three attempts total.
    [Fact]
    public async Task ExecuteDueCycleAsync_ShouldKeepAttemptLimit_WhenSetupWaitPrecedesTransientFailures()
    {
        var harness = new CycleHarness();
        harness.ConfigureLateSetupFailure("AllowanceZero");
        await harness.ExecuteAsync(CancellationToken.None);
        harness.AdvanceTo(harness.NextWakeUpUtc);
        harness.ConfigureCatalogueFailure(MarketCategoriesFailureCategory.Timeout);

        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("Failed", harness.CycleOutcome);
        Assert.Equal(3, harness.PrerequisiteAttempts);
        Assert.Equal(3, harness.CatalogueCalls);

        harness.ClearCatalogueFailure();
        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("SlotAlreadyObserved", harness.Status);
        Assert.Equal(3, harness.CatalogueCalls);
        Assert.Equal(0, harness.PublishedCategories);
    }

    // WI2: racing setup changes cannot create a fourth attempt even though none of the denials observed the slot.
    [Fact]
    public async Task ExecuteDueCycleAsync_ShouldStopAtAttemptLimit_WhenSetupChangesOnEveryAttempt()
    {
        var harness = new CycleHarness();
        harness.ConfigureLateSetupFailure("MissingCredentials");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await harness.ExecuteAsync(CancellationToken.None);
            Assert.Equal("Pending", harness.CycleOutcome);
            harness.AdvanceTo(harness.NextWakeUpUtc);
        }

        harness.ClearCatalogueFailure();
        await harness.ExecuteAsync(CancellationToken.None);
        Assert.Equal("Failed", harness.CycleOutcome);
        Assert.Equal(3, harness.PrerequisiteAttempts);
        Assert.Equal(3, harness.CatalogueCalls);
        Assert.Equal(0, harness.PublishedCategories);
    }

    private static MarketCategoryInstrumentCollection CreateCollection(string categoryCode)
    {
        var instrument = CreateInstrument($"{categoryCode}-EPIC");
        return new(
            BrokerEnvironmentKind.Demo,
            categoryCode,
            new(150, [0], 1, 1),
            [instrument]);
    }

    private static MarketCategoryInstrument CreateInstrument(string epic) =>
        new(
            epic,
            $"Instrument {epic}",
            "INDEX",
            null,
            null,
            1m,
            true,
            1m,
            null,
            "TRADEABLE",
            0,
            10m,
            11m,
            12m,
            9m,
            1m,
            10m,
            null,
            5);

    private static MarketCategoryInstrumentRunProvenance CreateProvenance(string categoryCode, DateTimeOffset now) =>
        new(
            Guid.NewGuid(),
            BrokerEnvironmentKind.Demo,
            "IgDemo",
            categoryCode,
            1,
            new(2026, 9, 28),
            0,
            1,
            now,
            new(150, [0], 1, 1),
            new(MarketCategoryInstrumentDataQualityStatus.CompleteValidated, 1, 0),
            Guid.NewGuid(),
            1);

    public sealed class CycleHarness
    {
        private static readonly TradingScheduleConfiguration Schedule = new(
            new(9, 0),
            new(17, 0),
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            WeekendBehavior.ExcludeWeekends,
            [],
            "UTC");
        private readonly FakeConfigurationStore configurationStore = new(Schedule);
        private readonly FakeEnvironmentResolver environmentResolver = new();
        private readonly FakeMarketCategoriesGateway categoryGateway = new();
        private readonly FakeScheduleGuard scheduleGuard;
        private readonly FakeFrequencyReader frequencyReader = new();

        private FakeClock Clock { get; } = new(new DateTimeOffset(2026, 9, 28, 10, 0, 0, TimeSpan.Zero));
        private FakeCycleStore CycleStore { get; } = new();
        private FakeInterestReader InterestReader { get; } = new();
        private FakeCategorySnapshotStore CategorySnapshotStore { get; } = new();
        private FakeInstrumentsGateway Gateway { get; } = new();
        private FakeInstrumentWriter Writer { get; } = new();
        public string? Status { get; private set; }
        public int CompletedCategories { get; private set; }
        public int FailedCategories { get; private set; }
        public int PublishedCategories => Writer.WritesCount;
        public string? CycleOutcome => CycleStore.LastCycleOutcome;
        public string? PrerequisiteError => CycleStore.PrerequisiteError;
        public int PrerequisiteAttempts => CycleStore.PrerequisiteAttempts;
        public int CatalogueCalls => categoryGateway.Calls;
        public DateTimeOffset Now => Clock.Now;
        public DateTimeOffset NextWakeUpUtc { get; private set; }

        public CycleHarness()
        {
            scheduleGuard = new(Clock);
        }

        public void SeedSnapshot(string categoryCode, string epic) =>
            Writer.SeedSnapshot(categoryCode, epic, Clock.Now);

        public string? SnapshotEpic(string categoryCode) => Writer.ReadEpic(categoryCode);

        public int CategoryAttemptCount(string categoryCode) => CycleStore.CategoryAttempts.GetValueOrDefault(categoryCode);

        public void ConfigureFailureForFirstSelectedCategory() => Gateway.ConfigureFailureForA();

        public void ConfigureContentionForFirstSelectedCategory() => CycleStore.ContendedCategory = "A";

        public void ConfigureCloseDuringCollection() => Gateway.ConfigureClose(Clock.AdvanceTo);

        public Task ConfigureBlockingCollection() => Gateway.ConfigureBlockUntilCancelled();

        public void AdvanceTo(DateTimeOffset instant) => Clock.AdvanceTo(instant);

        public void ConfigureFrequency(int updatesPerDay) => frequencyReader.UpdatesPerDay = updatesPerDay;

        public void ConfigureSetup(bool credentialsReady, int? allowance)
        {
            configurationStore.CredentialsReady = credentialsReady;
            frequencyReader.Allowance = allowance;
        }

        public void ConfigureCatalogueFailure(MarketCategoriesFailureCategory category) => categoryGateway.Failure = new(category, "Test failure");

        public void ConfigureLateSetupFailure(string reason)
        {
            var setup = Enum.Parse<MarketCategoryPrerequisiteSetup>(reason);
            categoryGateway.Failure = new(
                setup == MarketCategoryPrerequisiteSetup.MissingCredentials
                    ? MarketCategoriesFailureCategory.UnsupportedEnvironment : MarketCategoriesFailureCategory.AllowanceExceeded,
                "Test setup failure") { Setup = setup };
        }

        public void ClearCatalogueFailure() => categoryGateway.Failure = null;

        internal Task<GetMarketCategoryInstrumentStatusResponse> ReadStatusAsync(
            string? outcome = null, int? slot = null, string? safeError = null)
        {
            var gate = new TradingScheduleGate();
            return new GetMarketCategoryInstrumentStatusHandler(
                environmentResolver, new(configurationStore), frequencyReader, CycleStore,
                new FakeStatusReader(outcome, slot, safeError), gate, new(gate, Clock), Clock)
                .HandleAsync(new(), CancellationToken.None);
        }

        private MarketCategoryInstrumentCycleCoordinator CreateCoordinator()
        {
            var configurationService = new PlatformConfigurationService(configurationStore);
            var refreshCategoriesHandler = new RefreshMarketCategoriesHandler(
                categoryGateway,
                CategorySnapshotStore,
                new FakeTimeProvider(Clock));
            return new(
                configurationService,
                environmentResolver,
                frequencyReader,
                InterestReader,
                CycleStore,
                CategorySnapshotStore,
                refreshCategoriesHandler,
                Gateway,
                Writer,
                new(new TradingScheduleGate(), Clock),
                scheduleGuard,
                new(),
                new(),
                Clock,
                new NullApplicationLogger());
        }

        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            var result = await CreateCoordinator().ExecuteDueCycleAsync(cancellationToken);
            Status = result.Status;
            CompletedCategories = result.CompletedCategories;
            FailedCategories = result.FailedCategories;
            NextWakeUpUtc = result.NextWakeUpUtc;
        }

        private sealed class FakeConfigurationStore(TradingScheduleConfiguration schedule) : IPlatformConfigurationStore
        {
            public bool CredentialsReady { get; set; } = true;

            public Task<TradingScheduleConfiguration> ReadTradingScheduleAsync(CancellationToken cancellationToken) =>
                Task.FromResult(schedule);

            Task<PlatformConfigurationSnapshot> IPlatformConfigurationStore.ApplyStartupConfigurationAsync(CancellationToken cancellationToken) =>
                Task.FromResult(CreateSnapshot());

            Task<PlatformConfigurationSnapshot> IPlatformConfigurationStore.GetCurrentAsync(CancellationToken cancellationToken) =>
                Task.FromResult(CreateSnapshot());

            Task<PlatformConfigurationSnapshot> IPlatformConfigurationStore.GetRuntimeAsync(
                PlatformEnvironmentKind? platformEnvironment,
                BrokerEnvironmentKind? brokerEnvironment,
                CancellationToken cancellationToken) =>
                Task.FromResult(CreateSnapshot());

            private PlatformConfigurationSnapshot CreateSnapshot() =>
                new(
                    PlatformEnvironmentKind.Development,
                    BrokerEnvironmentKind.Demo,
                    schedule,
                    new(1, 1, 2, 10, 60),
                    new("Recorded", null),
                    new(CredentialsReady, true, true),
                    false,
                    true,
                    DateTimeOffset.UnixEpoch,
                    false);
        }

        private sealed class FakeEnvironmentResolver : IAppliedBrokerEnvironmentContextResolver
        {
            private static readonly AppliedBrokerEnvironmentContext Applied = new(
                Guid.NewGuid(),
                "IG",
                "Demo",
                "Active",
                "Available",
                "IgDemo",
                true,
                true);

            Task<AppliedBrokerEnvironmentContext?> IAppliedBrokerEnvironmentContextResolver.ResolveAppliedAsync(CancellationToken cancellationToken) =>
                Task.FromResult<AppliedBrokerEnvironmentContext?>(Applied);

            Task<AppliedBrokerEnvironmentContext?> IAppliedBrokerEnvironmentContextResolver.ResolveAsync(Guid brokerEnvironmentId, CancellationToken cancellationToken) =>
                Task.FromResult<AppliedBrokerEnvironmentContext?>(Applied);
        }

        private sealed class FakeFrequencyReader : IMarketCategoryInstrumentFrequencyReader
        {
            public int? Allowance { get; set; } = 20;
            public int UpdatesPerDay { get; set; } = 1;

            Task<MarketCategoryInstrumentFrequency> IMarketCategoryInstrumentFrequencyReader.ReadAsync(
                BrokerEnvironmentKind appliedBrokerEnvironment,
                CancellationToken cancellationToken) =>
                Task.FromResult(new MarketCategoryInstrumentFrequency(UpdatesPerDay, null, null, Allowance));
        }

        private sealed class FakeStatusReader(string? outcome, int? slot, string? safeError) : IMarketCategoryInstrumentStatusReader
        {
            public Task<MarketCategoryInstrumentCollectionStatus> ReadAsync(
                BrokerEnvironmentKind appliedBrokerEnvironment, DateOnly tradingDay, CancellationToken cancellationToken) =>
                Task.FromResult(new MarketCategoryInstrumentCollectionStatus(
                    appliedBrokerEnvironment, tradingDay, null, slot, outcome,
                    outcome == "Pending" ? "Pending" : null, safeError, 0, 20, []));
        }

        private sealed class FakeInterestReader : IMarketCategoryInstrumentInterestReader
        {
            private static readonly MarketCategoryInstrumentInterestState Selected = new(1, [new("A", true), new("B", true)]);

            Task<MarketCategoryInstrumentInterestState> IMarketCategoryInstrumentInterestReader.ReadAsync(
                BrokerEnvironmentKind appliedBrokerEnvironment,
                CancellationToken cancellationToken) => Task.FromResult(Selected);
        }

        private sealed class FakeMarketCategoriesGateway : IMarketCategoriesGateway
        {
            public MarketCategoriesGatewayResult.Failed? Failure { get; set; }
            public int Calls { get; private set; }

            Task<MarketCategoriesGatewayResult> IMarketCategoriesGateway.GetAsync(CancellationToken cancellationToken) =>
                Task.FromResult<MarketCategoriesGatewayResult>(
                    new MarketCategoriesGatewayResult.Succeeded([new("A", false), new("B", false)]));

            Task<MarketCategoriesGatewayResult> IMarketCategoriesGateway.GetAsync(
                MarketCategoryInstrumentRequestBudgetContext requestBudgetContext,
                CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult<MarketCategoriesGatewayResult>(
                    Failure is { } failed ? failed : new MarketCategoriesGatewayResult.Succeeded([new("A", false), new("B", false)]));
            }
        }

        private sealed class FakeCategorySnapshotStore : IMarketCategorySnapshotStore
        {
            private MarketCategorySnapshot? Snapshot { get; set; }

            public FakeCategorySnapshotStore() =>
                Snapshot = new(
                    [new("A", false), new("B", false)],
                    new DateTimeOffset(2026, 9, 28, 9, 0, 0, TimeSpan.Zero),
                    1);

            Task<MarketCategorySnapshot?> IMarketCategorySnapshotStore.GetAsync(CancellationToken cancellationToken) =>
                Task.FromResult(Snapshot);

            Task<MarketCategorySnapshot> IMarketCategorySnapshotStore.ReplaceAsync(MarketCategorySnapshot snapshot, CancellationToken cancellationToken)
            {
                Snapshot = snapshot with { Revision = Snapshot?.Revision + 1 ?? 1 };
                return Task.FromResult(Snapshot);
            }

            Task<MarketCategorySnapshot> IMarketCategorySnapshotStore.ReplaceScheduledAsync(
                MarketCategorySnapshot snapshot,
                MarketCategoryInstrumentCycleLease lease,
                CancellationToken cancellationToken) =>
                ((IMarketCategorySnapshotStore)this).ReplaceAsync(snapshot, cancellationToken);
        }

        private sealed class FakeCycleStore : IMarketCategoryInstrumentCycleStore
        {
            public string? ContendedCategory { get; set; }

            async Task<MarketCategoryInstrumentCategoryAdmission> IMarketCategoryInstrumentCycleStore.AdmitCategoryAsync(
                MarketCategoryInstrumentCycleLease lease, string categoryCode, long catalogueRevision,
                DateTimeOffset nowUtc, CancellationToken cancellationToken)
            {
                if (ContendedCategory == categoryCode)
                {
                    return new(MarketCategoryInstrumentCategoryAdmissionKind.Contended);
                }

                var reserved = await ((IMarketCategoryInstrumentCycleStore)this)
                    .TryReserveCategoryAttemptAsync(lease, categoryCode, nowUtc, cancellationToken);
                return new(reserved ? MarketCategoryInstrumentCategoryAdmissionKind.Acquired
                    : MarketCategoryInstrumentCategoryAdmissionKind.Unavailable);
            }

            public Dictionary<string, int> CategoryAttempts { get; } = new(StringComparer.Ordinal);
            public string? LastCycleOutcome { get; private set; }
            public string? PrerequisiteError { get; private set; }
            public int PrerequisiteAttempts { get; private set; }
            private MarketCategoryInstrumentCycleLease? latestLease;

            Task<MarketCategoryInstrumentSlotProgress?> IMarketCategoryInstrumentCycleStore.GetLatestProgressAsync(
                BrokerEnvironmentKind environment,
                CancellationToken cancellationToken) =>
                Task.FromResult<MarketCategoryInstrumentSlotProgress?>(
                    latestLease is { } lease && LastCycleOutcome is ("Completed" or "Failed" or "Idle" or "Skipped")
                        ? new(lease.TradingDay, lease.ScheduledSlot, lease.EffectiveUpdatesPerDay,
                            lease.ScheduleRevision.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        : null);

            Task<long?> IMarketCategoryInstrumentCycleStore.TryAcquireLeaseAsync(
                MarketCategoryInstrumentCycleLease lease,
                DateTimeOffset nowUtc,
                TimeSpan leaseDuration,
                CancellationToken cancellationToken)
            {
                latestLease = lease;
                LastCycleOutcome = "Running";
                return Task.FromResult<long?>(1);
            }

            Task<bool> IMarketCategoryInstrumentCycleStore.TryRenewLeaseAsync(
                MarketCategoryInstrumentCycleLease lease,
                DateTimeOffset nowUtc,
                TimeSpan leaseDuration,
                CancellationToken cancellationToken) => Task.FromResult(nowUtc < lease.WindowEndUtc);

            Task<bool> IMarketCategoryInstrumentCycleStore.TryBeginCategoryPrerequisiteAsync(
                MarketCategoryInstrumentCycleLease lease,
                DateTimeOffset nowUtc,
                CancellationToken cancellationToken)
            {
                if (nowUtc >= lease.WindowEndUtc || PrerequisiteAttempts >= 3)
                {
                    return Task.FromResult(false);
                }

                PrerequisiteAttempts++;
                return Task.FromResult(true);
            }

            Task<bool> IMarketCategoryInstrumentCycleStore.TryReserveCategoryAttemptAsync(
                MarketCategoryInstrumentCycleLease lease,
                string categoryCode,
                DateTimeOffset nowUtc,
                CancellationToken cancellationToken)
            {
                CategoryAttempts[categoryCode] = CategoryAttempts.GetValueOrDefault(categoryCode) + 1;
                return Task.FromResult(nowUtc < lease.WindowEndUtc);
            }

            Task<bool> IMarketCategoryInstrumentCycleStore.CompleteCategoryPrerequisiteAsync(
                MarketCategoryInstrumentCycleLease lease,
                DateTimeOffset nowUtc,
                bool succeeded,
                string? safeError,
                CancellationToken cancellationToken)
            {
                PrerequisiteError = safeError;
                if (!succeeded)
                {
                    LastCycleOutcome = Enum.TryParse<MarketCategoryPrerequisiteSetup>(safeError, out _) ? "Pending" : "Failed";
                }

                return Task.FromResult(nowUtc < lease.WindowEndUtc);
            }

            Task<bool> IMarketCategoryInstrumentCycleStore.CompleteCategoryAttemptAsync(
                MarketCategoryInstrumentCycleLease lease,
                string categoryCode,
                DateTimeOffset nowUtc,
                bool succeeded,
                string? safeError,
                CancellationToken cancellationToken) => Task.FromResult(true);

            Task<bool> IMarketCategoryInstrumentCycleStore.HasRequestBudgetAsync(
                MarketCategoryInstrumentCycleLease lease,
                CancellationToken cancellationToken) => Task.FromResult(true);

            Task<bool> IMarketCategoryInstrumentCycleStore.TryConsumeManualRequestBudgetAsync(
                BrokerEnvironmentKind environment,
                DateOnly tradingDay,
                int scheduledSlot,
                long scheduleRevision,
                DateTimeOffset nowUtc,
                DateTimeOffset windowEndUtc,
                int requestCount,
                CancellationToken cancellationToken) => Task.FromResult(nowUtc < windowEndUtc);

            Task<bool> IMarketCategoryInstrumentCycleStore.CompleteCycleAsync(
                MarketCategoryInstrumentCycleLease lease,
                DateTimeOffset nowUtc,
                string outcome,
                CancellationToken cancellationToken)
            {
                LastCycleOutcome = outcome;
                return Task.FromResult(true);
            }

            Task IMarketCategoryInstrumentCycleStore.RecordMissedSlotsAsync(
                MarketCategoryInstrumentCycleLease lease,
                IReadOnlyList<int> missedSlotIndexes,
                CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private sealed class NullApplicationLogger : IPlatformApplicationLogger
        {
            public void LogWarning(string message) { }

            public void LogWarning(Exception exception, string message) { }

            public void LogError(Exception exception, string message) { }

            public void LogInformation(string message, params object?[] arguments) { }
        }

        private sealed class FakeScheduleGuard(FakeClock clock) : IMarketCategoryInstrumentScheduleGuard
        {
            Task<bool> IMarketCategoryInstrumentScheduleGuard.IsStillActiveAsync(
                BrokerEnvironmentKind environment,
                MarketCategoryInstrumentRequestBudgetContext context,
                CancellationToken cancellationToken) =>
                Task.FromResult(!context.ScheduleCancellationToken.IsCancellationRequested
                    && clock.Now < context.ScheduleWindowEndUtc);
        }

        private sealed class FakeInstrumentsGateway : IMarketCategoryInstrumentsGateway
        {
            private Func<BrokerEnvironmentKind, string, MarketCategoryInstrumentRequestBudgetContext, CancellationToken, Task<MarketCategoryInstrumentCollectionResult>> OnCollect { get; set; } =
                (_, categoryCode, _, _) => Task.FromResult(
                    (MarketCategoryInstrumentCollectionResult)new MarketCategoryInstrumentCollectionResult.Complete(
                        CreateCollection(categoryCode)));

            public void ConfigureFailureForA() =>
                OnCollect = (_, categoryCode, _, _) => Task.FromResult(
                    categoryCode == "A"
                        ? (MarketCategoryInstrumentCollectionResult)new MarketCategoryInstrumentCollectionResult.Failed(
                            new(MarketCategoryInstrumentFailureCategory.Unavailable, true))
                        : new MarketCategoryInstrumentCollectionResult.Complete(CreateCollection(categoryCode)));

            public void ConfigureClose(Action<DateTimeOffset> advanceTo) =>
                OnCollect = (_, categoryCode, context, _) =>
                {
                    advanceTo(context.ScheduleWindowEndUtc!.Value);

                    return Task.FromResult(
                        (MarketCategoryInstrumentCollectionResult)new MarketCategoryInstrumentCollectionResult.Complete(
                            CreateCollection(categoryCode)));
                };

            public Task ConfigureBlockUntilCancelled()
            {
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                OnCollect = async (_, _, _, cancellationToken) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    throw new InvalidOperationException("Unreachable.");
                };
                return started.Task;
            }

            Task<MarketCategoryInstrumentCollectionResult> IMarketCategoryInstrumentsGateway.CollectCompleteAsync(
                BrokerEnvironmentKind appliedBrokerEnvironment,
                string categoryCode,
                MarketCategoryInstrumentRequestBudgetContext requestBudgetContext,
                CancellationToken cancellationToken) =>
                OnCollect(appliedBrokerEnvironment, categoryCode, requestBudgetContext, cancellationToken);
        }

        private sealed class FakeInstrumentWriter : IMarketCategoryInstrumentSnapshotWriter
        {
            private Dictionary<string, MarketCategoryInstrumentSnapshot> Snapshots { get; } = new(StringComparer.Ordinal);
            private List<string> Writes { get; } = [];
            public int WritesCount => Writes.Count;

            public string? ReadEpic(string categoryCode) =>
                Snapshots.TryGetValue(categoryCode, out var snapshot) ? snapshot.Instruments.Single().Epic : null;

            public void SeedSnapshot(string categoryCode, string epic, DateTimeOffset now) =>
                Snapshots[categoryCode] = new(1, CreateProvenance(categoryCode, now), [CreateInstrument(epic)]);

            Task<MarketCategoryInstrumentSnapshot> IMarketCategoryInstrumentSnapshotWriter.SaveCompleteAsync(
                MarketCategoryInstrumentCollection collection,
                MarketCategoryInstrumentRunProvenance provenance,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var snapshot = new MarketCategoryInstrumentSnapshot(
                    Snapshots.GetValueOrDefault(collection.CategoryCode)?.SnapshotVersion + 1 ?? 1,
                    provenance,
                    collection.Instruments);
                Snapshots[collection.CategoryCode] = snapshot;
                Writes.Add(collection.CategoryCode);
                return Task.FromResult(snapshot);
            }
        }
    }

    private sealed class FakeTimeProvider(FakeClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.Now;
    }

    private sealed class FakeClock(DateTimeOffset initialUtc) : IMarketCategoryInstrumentClock
    {
        private readonly List<(DateTimeOffset Deadline, CancellationTokenSource Source)> deadlines = [];

        public DateTimeOffset Now { get; private set; } = initialUtc;

        DateTimeOffset IMarketCategoryInstrumentClock.GetUtcNow() => Now;

        Task IMarketCategoryInstrumentClock.DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdvanceTo(Now.Add(delay));
            return Task.CompletedTask;
        }

        CancellationTokenSource IMarketCategoryInstrumentClock.CreateDeadlineCancellationSource(TimeSpan delay)
        {
            var source = new CancellationTokenSource();
            deadlines.Add((Now.Add(delay), source));
            return source;
        }

        public void AdvanceTo(DateTimeOffset instant)
        {
            Now = instant.ToUniversalTime();
            foreach (var (deadline, source) in deadlines.Where(item => item.Deadline <= Now && !item.Source.IsCancellationRequested))
            {
                source.Cancel();
            }
        }
    }
}
