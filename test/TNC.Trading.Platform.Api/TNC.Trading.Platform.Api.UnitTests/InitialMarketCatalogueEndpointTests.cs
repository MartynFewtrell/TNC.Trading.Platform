using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TNC.Trading.Platform.Api.Features.Platform;
using TNC.Trading.Platform.Application.Authentication;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;

namespace TNC.Trading.Platform.Api.UnitTests;

public sealed class InitialMarketCatalogueEndpointTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Plan step 3.1.3: rejected callers never enter admission, and only an explicit Operator role can retry.</summary>
    [Theory]
    [InlineData(null, false, 401)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Viewer, false, 403)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Viewer, true, 403)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Administrator, true, 403)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Administrator, false, 200)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Operator, false, 200)]
    [InlineData(PlatformAuthenticationDefaults.Roles.Operator, true, 200)]
    public async Task Request_WithRoleAndIntent_EnforcesDistinctAdmissionAuthority(string? role, bool retry, int status)
    {
        var fixture = new AdmissionDependencies();
        var result = await fixture.PostAsync(role, retry, fixture.EnvironmentId);

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(status == 200 ? 1 : 0, fixture.AdmissionCalls);
        if (status == 200)
        {
            Assert.Equal(retry ? 42L : (long?)null, fixture.LastFailedRequestId);
        }
    }

    /// <summary>Plan steps 3.1.1 and 3.1.3: a stale or absent applied identity cannot reach durable admission.</summary>
    [Theory]
    [InlineData(true, 400)]
    [InlineData(false, 409)]
    public async Task Request_WithInvalidEnvironment_RejectsBeforeAdmission(bool empty, int status)
    {
        var fixture = new AdmissionDependencies();
        var result = await fixture.PostAsync(PlatformAuthenticationDefaults.Roles.Operator, false,
            empty ? Guid.Empty : Guid.NewGuid());

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, fixture.AdmissionCalls);
    }

    /// <summary>Plan step 3.1.3: missing setup never admits a request, while positive configured allowance does not imply current budget is available.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(10, false)]
    public async Task Request_WithMissingSetup_ReturnsSetupRequiredWithoutWork(int? allowance, bool hasCredentials)
    {
        var fixture = new AdmissionDependencies { Allowance = allowance, HasCredentials = hasCredentials };

        var result = await fixture.PostAsync(PlatformAuthenticationDefaults.Roles.Operator, false, fixture.EnvironmentId);

        Assert.Equal("SetupRequired", Assert.IsType<Ok<InitialMarketCatalogueAdmissionResponse>>(result).Value?.Outcome);
        Assert.Equal(0, fixture.NewRequests);
    }

    /// <summary>Plan step 3.1.3: POST reuses saved work, but a winning snapshot and unmet retry eligibility do not start more work. SQL integration tests exercise the real store.</summary>
    [Fact]
    public async Task Request_WithSavedState_PassesThroughIdempotentAdmission()
    {
        var fixture = new AdmissionDependencies();
        async Task<InitialMarketCatalogueAdmissionResponse> Post(bool retry = false) =>
            Assert.IsType<Ok<InitialMarketCatalogueAdmissionResponse>>(await fixture.PostAsync(
                PlatformAuthenticationDefaults.Roles.Operator, retry, fixture.EnvironmentId)).Value!;

        Assert.Equal("RetryNotAvailable", (await Post(true)).Outcome);
        Assert.Equal("WaitingForAllowance", (await Post()).Status?.State);
        Assert.Equal("WaitingForAllowance", (await Post()).Status?.State);
        Assert.Equal(1, fixture.NewRequests);
        fixture.HasSavedSnapshot = true;
        Assert.Equal("SnapshotAlreadySaved", (await Post()).Outcome);
        Assert.Equal(1, fixture.NewRequests);
    }

    /// <summary>Plan step 3.1.3: a store/setup failure returns a fixed safe problem rather than its exception text.</summary>
    [Fact]
    public async Task Request_WhenAdmissionFails_ReturnsSafeProblemDetails()
    {
        var fixture = new AdmissionDependencies { FailAdmission = true };
        var result = await fixture.PostAsync(PlatformAuthenticationDefaults.Roles.Operator, false, fixture.EnvironmentId);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(503, problem.StatusCode);
        Assert.Equal("The initial catalogue request is unavailable.", problem.ProblemDetails.Detail);
    }

    /// <summary>Plan step 3.1.2: the existing read exposes safe saved failure only until a snapshot (including empty) wins.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToResponse_WithFailedRequestAndOptionalSnapshot_PrefersSavedCatalogue(bool saved)
    {
        var response = new GetMarketCategoriesWithInterestResponse(true, BrokerEnvironmentKind.Demo,
            saved ? new MarketCategorySnapshot([], Now) : null, 0, [], null,
            InitialCatalogue: new(InitialMarketCatalogueState.Failed, Now, null, MarketCategoriesFailureCategory.Timeout, 42),
            InitialCatalogueSetupReady: true).ToResponse();

        Assert.Empty(response.Categories);
        if (saved)
        {
            Assert.Equal(Now, response.LastRefreshedAtUtc);
            Assert.Null(response.InitialCatalogue);
            Assert.Null(response.InitialCatalogueSetupReady);
        }
        else
        {
            var status = Assert.IsType<InitialMarketCatalogueStatusResponse>(response.InitialCatalogue);
            Assert.Equal("Failed", status.State);
            Assert.Equal("The market category provider timed out.", status.FailureDetail);
            Assert.True(status.RetryEligible);
            Assert.Equal(42L, status.RequestId);
        }
    }

    /// <summary>Plan step 3.1.3: setup and local allowance blocks never map to retryable provider failures.</summary>
    [Fact]
    public void ToResponse_WithSetupOrUnknownFailure_DisablesRetry()
    {
        var waiting = new InitialMarketCatalogueStatus(InitialMarketCatalogueState.WaitingForSetup, Now, null, null, 42).ToResponse();
        var unknown = new InitialMarketCatalogueStatus(InitialMarketCatalogueState.Failed, Now, null,
            (MarketCategoriesFailureCategory)int.MaxValue, 42).ToResponse();
        var tooSmall = new InitialMarketCatalogueStatus(InitialMarketCatalogueState.WaitingForSetup, Now, null,
            MarketCategoriesFailureCategory.AllowanceTooSmall, 42).ToResponse();

        Assert.Null(waiting!.FailureDetail);
        Assert.False(waiting.RetryEligible);
        Assert.Equal("The initial market category download failed.", unknown!.FailureDetail);
        Assert.False(unknown.RetryEligible);
        Assert.Equal("AllowanceTooSmall", tooSmall!.SafeReason);
        Assert.Equal("The configured daily allowance is too small to download market categories.", tooSmall.FailureDetail);
        Assert.False(tooSmall.RetryEligible);
    }

    /// <summary>Plan step 3.1.1: a POST cannot omit the expected applied environment.</summary>
    [Fact]
    public void Deserialize_WithoutExpectedEnvironment_RejectsRequest() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<InitialMarketCatalogueHttpRequest>("{}"));

    /// <summary>WI1 retry fencing: no unbound or ambiguous retry can reach admission.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(true, 0L)]
    [InlineData(false, 42L)]
    public async Task Request_WithInvalidRetryTarget_RejectsBeforeAdmission(bool retry, long? failedRequestId)
    {
        var fixture = new AdmissionDependencies();
        var result = await fixture.PostAsync(PlatformAuthenticationDefaults.Roles.Operator, retry, fixture.EnvironmentId,
            new() { ExpectedEnvironmentId = fixture.EnvironmentId, Retry = retry, FailedRequestId = failedRequestId });
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, fixture.AdmissionCalls);
    }

    private sealed class AdmissionDependencies : IAppliedBrokerEnvironmentContextResolver, IInitialMarketCatalogueRequestStore
    {
        public Guid EnvironmentId { get; } = Guid.NewGuid();
        public int? Allowance { get; init; } = 10;
        public bool HasCredentials { get; init; } = true;
        public bool HasSavedSnapshot { get; set; }
        public bool FailAdmission { get; init; }
        public int AdmissionCalls { get; private set; }
        public int NewRequests { get; private set; }
        public long? LastFailedRequestId { get; private set; }
        private InitialMarketCatalogueStatus? status;

        public Task<IResult> PostAsync(string? role, bool retry, Guid expected, InitialMarketCatalogueHttpRequest? request = null)
        {
            var identity = role is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test");
            return MarketCategoryInstrumentEndpoints.RequestInitialCatalogueAsync(
                request ?? new() { ExpectedEnvironmentId = expected, Retry = retry, FailedRequestId = retry ? 42 : null },
                new ClaimsPrincipal(identity), new RequestInitialMarketCatalogueHandler(this, this), CancellationToken.None);
        }

        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            ResolveAsync(EnvironmentId, cancellationToken);

        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(new(id, "IG", "Demo", "Active", "Available", "IgDemo", true, true));

        public Task<InitialMarketCatalogueStatus?> GetStatusAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(status);

        public Task<InitialMarketCatalogueAdmissionResult> AdmitAsync(AppliedBrokerEnvironmentContext applied,
            BrokerEnvironmentKind kind, long? failedRequestId, CancellationToken cancellationToken)
        {
            AdmissionCalls++;
            LastFailedRequestId = failedRequestId;
            if (FailAdmission)
            {
                throw new InvalidOperationException("internal storage diagnostic");
            }
            if (HasSavedSnapshot)
            {
                return Task.FromResult(new InitialMarketCatalogueAdmissionResult(InitialMarketCatalogueAdmissionOutcome.SnapshotAlreadySaved));
            }
            if (!HasCredentials || Allowance is null or <= 0)
            {
                return Task.FromResult(new InitialMarketCatalogueAdmissionResult(InitialMarketCatalogueAdmissionOutcome.SetupRequired));
            }
            if (failedRequestId is not null)
            {
                return Task.FromResult(new InitialMarketCatalogueAdmissionResult(InitialMarketCatalogueAdmissionOutcome.RetryNotAvailable));
            }
            if (status is null)
            {
                NewRequests++;
                status = new(InitialMarketCatalogueState.WaitingForAllowance, Now, null, null, 43);
            }
            return Task.FromResult(new InitialMarketCatalogueAdmissionResult(InitialMarketCatalogueAdmissionOutcome.Accepted, status));
        }

        public Task<InitialMarketCatalogueClaim?> ClaimAsync(AppliedBrokerEnvironmentContext applied, BrokerEnvironmentKind kind,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> MarkRunningAsync(InitialMarketCatalogueClaim claim, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task FinishAsync(InitialMarketCatalogueClaim claim, InitialMarketCatalogueState state, DateTimeOffset? nextWindowOpeningUtc,
            MarketCategoriesFailureCategory? failure, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
