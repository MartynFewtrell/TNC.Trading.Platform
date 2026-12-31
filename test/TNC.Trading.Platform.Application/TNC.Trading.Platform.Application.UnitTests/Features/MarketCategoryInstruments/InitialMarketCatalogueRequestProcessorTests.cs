using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.UnitTests.Features.MarketCategoryInstruments;

public sealed class InitialMarketCatalogueRequestProcessorTests
{
    private static readonly DateTimeOffset MondayNoon = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>WI1: an admitted request outside the window remains pending without spending or calling IG.</summary>
    [Fact]
    public async Task ProcessNextAsync_ShouldWaitForOpening_WhenBeforeWindow()
    {
        var fixture = new Dependencies(MondayNoon.AddHours(-6));
        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueState.WaitingForWindow, fixture.State);
        Assert.Equal(MondayNoon.AddHours(-4), fixture.NextWindow);
        Assert.Equal(0, fixture.FitChecks);
        Assert.Equal(0, fixture.ProviderCalls);
    }

    /// <summary>WI1: a configured but exhausted allowance defers even the first provider call.</summary>
    [Fact]
    public async Task ProcessNextAsync_ShouldWaitForAllowance_WhenFreshAttemptDoesNotFitRemainingBudget()
    {
        var fixture = new Dependencies(MondayNoon) { BudgetDenial = MarketCategoryInstrumentFailureCategory.AllowanceExceeded };
        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueState.WaitingForAllowance, fixture.State);
        Assert.Equal(1, fixture.FitChecks);
        Assert.Equal(0, fixture.ProviderCalls);
    }

    [Fact]
    public async Task ProcessNextAsync_ShouldRequeueWithoutProviderWork_WhenCatalogueAdmissionIsContended()
    {
        var fixture = new Dependencies(MondayNoon) { CanMarkRunning = false };
        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueState.Queued, fixture.State);
        Assert.Equal(0, fixture.ProviderCalls);
    }

    /// <summary>WI1: incomplete setup prevents admission; a stale environment ID cannot trigger another environment.</summary>
    [Fact]
    public async Task HandleAsync_ShouldNotQueue_WhenSetupOrEnvironmentIsUnavailable()
    {
        var fixture = new Dependencies(MondayNoon) { HasCredentials = false };
        var handler = new RequestInitialMarketCatalogueHandler(fixture, fixture);
        var missing = await handler.HandleAsync(fixture.EnvironmentId, failedRequestId: null, CancellationToken.None);
        var switched = await handler.HandleAsync(Guid.NewGuid(), failedRequestId: null, CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.SetupRequired, missing.Outcome);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.EnvironmentUnavailable, switched.Outcome);
        Assert.Null(fixture.State);
        Assert.Equal(0, fixture.ProviderCalls);
    }

    /// <summary>WI1: an unset/zero allowance is missing setup, not consumption of a configured budget.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task ProcessNextAsync_ShouldWaitForSetup_WhenAllowanceIsNotPositive(int? configuredAllowance)
    {
        var fixture = new Dependencies(MondayNoon) { ConfiguredAllowance = configuredAllowance };
        var handler = new RequestInitialMarketCatalogueHandler(fixture, fixture);
        Assert.Equal(InitialMarketCatalogueAdmissionOutcome.SetupRequired,
            (await handler.HandleAsync(fixture.EnvironmentId, failedRequestId: null, CancellationToken.None)).Outcome);
        Assert.Null(fixture.State);

        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueState.WaitingForSetup, fixture.State);
        Assert.Equal(0, fixture.FitChecks);
        Assert.Equal(0, fixture.ProviderCalls);
    }

    /// <summary>WI1: an environment change after claiming leaves the old request pending and does not publish.</summary>
    [Fact]
    public async Task ProcessNextAsync_ShouldRequeue_WhenProviderDetectsEnvironmentChange()
    {
        var fixture = new Dependencies(MondayNoon) { SwitchDuringAccess = true };
        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(InitialMarketCatalogueState.Queued, fixture.State);
        Assert.Equal(0, fixture.ProviderCalls);
        Assert.Null(fixture.Snapshot);
    }

    /// <summary>WI1: guarded success saves a snapshot; provider failures persist only a safe category.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessNextAsync_ShouldRecordOutcome_WithoutExposingProviderText(bool rejected)
    {
        var fixture = new Dependencies(MondayNoon) { Reject = rejected };
        await fixture.CreateProcessor().ProcessNextAsync(CancellationToken.None);

        Assert.Equal(1, fixture.ProviderCalls);
        Assert.Equal(rejected ? InitialMarketCatalogueState.Failed : InitialMarketCatalogueState.Completed, fixture.State);
        if (rejected)
        {
            Assert.Equal(MarketCategoriesFailureCategory.Rejected, fixture.Failure);
            Assert.Null(fixture.Snapshot);
        }
        else
        {
            Assert.Equal("TEST", Assert.Single(Assert.IsType<MarketCategorySnapshot>(fixture.Snapshot).Categories).Code);
            Assert.Null(fixture.Failure);
        }
    }

    private sealed class Dependencies(DateTimeOffset now) : TimeProvider, IMarketCategoryInstrumentClock,
        IAppliedBrokerEnvironmentContextResolver, IPlatformConfigurationStore, IMarketCategoryInstrumentFrequencyReader,
        IProtectedCredentialService, IInitialMarketCatalogueRequestStore, IMarketCategoryInstrumentRequestBudget,
        IMarketCategoriesGateway, IMarketCategorySnapshotStore, IMarketCategoryInstrumentScheduleGuard
    {
        public Guid EnvironmentId { get; } = Guid.NewGuid();
        public bool HasCredentials { get; init; } = true;
        public int? ConfiguredAllowance { get; init; } = 10;
        public bool SwitchDuringAccess { get; init; }
        public bool Reject { get; init; }
        public bool CanMarkRunning { get; init; } = true;
        public MarketCategoryInstrumentFailureCategory? BudgetDenial { get; init; }
        public InitialMarketCatalogueState? State { get; private set; }
        public DateTimeOffset? NextWindow { get; private set; }
        public MarketCategoriesFailureCategory? Failure { get; private set; }
        public int ProviderCalls { get; private set; }
        public int FitChecks { get; private set; }
        public MarketCategorySnapshot? Snapshot { get; private set; }

        public InitialMarketCatalogueRequestProcessor CreateProcessor() =>
            new(this, this, new(this, this), new PlatformConfigurationService(this),
                new(new TradingScheduleGate(), this), this, this, new(this, this, this, this));

        public override DateTimeOffset GetUtcNow() => now;
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => throw new NotSupportedException();
        public CancellationTokenSource CreateDeadlineCancellationSource(TimeSpan delay) => new();

        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            ResolveAsync(EnvironmentId, cancellationToken);
        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(new(id, "IG", "Demo", "Active", "Available", "IgDemo", true, true));

        public Task<PlatformConfigurationSnapshot> ApplyStartupConfigurationAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<PlatformConfigurationSnapshot> GetCurrentAsync(CancellationToken cancellationToken) =>
            GetRuntimeAsync(null, null, cancellationToken);
        public Task<PlatformConfigurationSnapshot> GetRuntimeAsync(
            PlatformEnvironmentKind? platform, BrokerEnvironmentKind? kind, CancellationToken cancellationToken) =>
            Task.FromResult(new PlatformConfigurationSnapshot(
                PlatformEnvironmentKind.Live, BrokerEnvironmentKind.Demo,
                new(new(8, 0), new(16, 0), [DayOfWeek.Monday], WeekendBehavior.ExcludeWeekends, [], "UTC"),
                new(1, 2, 2, 60, 5), new("RecordedOnly", "operator@example.com"), new(true, true, true), true, true, now, false));

        public Task<MarketCategoryInstrumentFrequency> ReadAsync(BrokerEnvironmentKind kind, CancellationToken cancellationToken) =>
            Task.FromResult(new MarketCategoryInstrumentFrequency(1, null, null, ConfiguredAllowance));
        public Task<CredentialPresence> GetPresenceAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(new CredentialPresence(HasCredentials, true, true));
        public Task<CredentialPresence> GetPresenceAsync(BrokerEnvironmentKind kind, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IgCredentials> GetCredentialsAsync(BrokerEnvironmentKind kind, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InitialMarketCatalogueStatus?> GetStatusAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<InitialMarketCatalogueAdmissionResult> AdmitAsync(AppliedBrokerEnvironmentContext applied,
            BrokerEnvironmentKind kind, long? failedRequestId, CancellationToken cancellationToken)
        {
            var setupReady = HasCredentials && ConfiguredAllowance > 0;
            if (setupReady)
            {
                State = InitialMarketCatalogueState.Queued;
            }

            return Task.FromResult(new InitialMarketCatalogueAdmissionResult(setupReady
                ? InitialMarketCatalogueAdmissionOutcome.Accepted : InitialMarketCatalogueAdmissionOutcome.SetupRequired));
        }

        public Task<InitialMarketCatalogueClaim?> ClaimAsync(AppliedBrokerEnvironmentContext applied,
            BrokerEnvironmentKind kind, CancellationToken cancellationToken) =>
            Task.FromResult<InitialMarketCatalogueClaim?>(new(applied.BrokerEnvironmentId, 1, Guid.NewGuid(), now.AddMinutes(2)));

        public Task<bool> MarkRunningAsync(InitialMarketCatalogueClaim claim, CancellationToken cancellationToken)
        {
            if (CanMarkRunning)
            {
                State = InitialMarketCatalogueState.Running;
            }

            return Task.FromResult(CanMarkRunning);
        }

        public Task FinishAsync(InitialMarketCatalogueClaim claim, InitialMarketCatalogueState state, DateTimeOffset? nextWindow,
            MarketCategoriesFailureCategory? failure, CancellationToken cancellationToken)
        {
            State = state;
            NextWindow = nextWindow;
            Failure = failure;
            return Task.CompletedTask;
        }

        public Task<MarketCategoryInstrumentFailureCategory?> CheckFitAsync(BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, long freshAttemptCost, long remainingAttemptCost, CancellationToken cancellationToken)
        {
            Assert.Equal(2L, freshAttemptCost);
            Assert.Equal(2L, remainingAttemptCost);
            FitChecks++;
            return Task.FromResult(BudgetDenial);
        }

        public Task<bool> TryReserveAsync(BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsStillActiveAsync(BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken) => Task.FromResult(true);

        Task<MarketCategoriesGatewayResult> IMarketCategoriesGateway.GetAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MarketCategoriesGatewayResult> GetAsync(MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken)
        {
            Assert.Equal(EnvironmentId, context.InitialCatalogueClaim?.BrokerEnvironmentId);
            if (SwitchDuringAccess)
            {
                throw new MarketCategoryInstrumentEnvironmentChangedException();
            }

            ProviderCalls++;
            return Task.FromResult<MarketCategoriesGatewayResult>(Reject
                ? new MarketCategoriesGatewayResult.Failed(MarketCategoriesFailureCategory.Rejected, "Not part of saved status")
                : new MarketCategoriesGatewayResult.Succeeded([new("TEST", false)]));
        }

        Task<MarketCategorySnapshot?> IMarketCategorySnapshotStore.GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot);
        public Task<MarketCategorySnapshot> ReplaceAsync(MarketCategorySnapshot snapshot, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MarketCategorySnapshot> ReplaceManualScheduledAsync(MarketCategorySnapshot snapshot, BrokerEnvironmentKind environment,
            MarketCategoryInstrumentRequestBudgetContext context, CancellationToken cancellationToken)
        {
            Snapshot = snapshot;
            return Task.FromResult(snapshot);
        }
    }
}
