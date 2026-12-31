using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TNC.Trading.Platform.Web.Components.Layout;
using TNC.Trading.Platform.Web.Components.Pages;

namespace TNC.Trading.Platform.Web.UnitTests;

public sealed class InitialMarketCatalogueTests
{
    private static readonly Guid EnvironmentId = Guid.Parse("04bc6313-6485-4367-a618-ebff1a0bd70d");
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private const string CataloguePath = "/api/platform/market-categories";
    private const string SummaryPath = "/api/platform/instrument-collection/status";
    private const long FailedRequestId = 42;

    /// <summary>
    /// Plan steps 3.2.2–3.2.5: one scoped POST starts the download. On completion the table renders
    /// before the status read can finish, the quota is refreshed once, and polling stops.
    /// </summary>
    [Theory]
    [InlineData("local-operator")]
    [InlineData("local-admin")]
    public async Task Render_WithReadyEmptyCatalogue_QueuesOnceAndPollsUntilSaved(string user)
    {
        var clock = new PollClock();
        var releaseSummary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var context = new PlatformComponentTestContext(user, null,
            _ => Catalogue(setup: true), _ => Summary(isDue: true, nextWakeUpUtc: Now),
            _ => Json(new { Outcome = "Accepted" }), _ => Catalogue("Queued"),
            _ => Catalogue("WaitingForAllowance"), _ => Catalogue(saved: true, code: "FX"),
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GatedSummaryContent(releaseSummary.Task,
                    SummaryBody(usedRequestBudget: 2, nextWakeUpUtc: Now.AddHours(1)))
            });
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();

        var queued = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), queued.Delay);
        const string SummarySelector = "[data-testid='market-category-collection-status']";
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Downloading market categories", cut.Markup, StringComparison.Ordinal);
            var summary = cut.Find(SummarySelector);
            Assert.Contains("Scheduled check: Due now.", summary.TextContent, StringComparison.Ordinal);
            Assert.Contains("0 used of 10", summary.TextContent, StringComparison.Ordinal);
            Assert.Null(summary.QuerySelector("time"));
        });
        Assert.Single(context.ApiHandler.Requests, request => request.Method == HttpMethod.Post);
        await cut.InvokeAsync(queued.Tick);

        var waiting = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), waiting.Delay);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Waiting for the shared daily request allowance", cut.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Setup required", cut.Markup, StringComparison.Ordinal);
            Assert.Empty(cut.FindAll("table"));
        });
        var post = context.ApiHandler.Requests[2];
        Assert.Equal(CataloguePath + "/initial-catalogue", new Uri(post.RequestUri).AbsolutePath);
        Assert.StartsWith("Bearer ", post.AuthorizationHeader, StringComparison.Ordinal);
        Assert.Contains($"\"expectedEnvironmentId\":\"{EnvironmentId}\"", post.Content, StringComparison.Ordinal);
        Assert.Contains("\"retry\":false", post.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("failedRequestId", post.Content, StringComparison.Ordinal);
        try
        {
            await cut.InvokeAsync(waiting.Tick);
            cut.WaitForAssertion(() =>
            {
                Assert.Contains("FX", cut.Find("[data-testid='market-categories-saved'] table").TextContent, StringComparison.Ordinal);
                Assert.Contains("0 used of 10", cut.Find(SummarySelector).TextContent, StringComparison.Ordinal);
            });
        }
        finally
        {
            releaseSummary.TrySetResult();
        }
        cut.WaitForAssertion(() =>
        {
            var summary = cut.Find(SummarySelector);
            Assert.Contains("2 used of 10", summary.TextContent, StringComparison.Ordinal);
            Assert.Contains("Next scheduled check:", summary.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Due now", summary.TextContent, StringComparison.Ordinal);
        });
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Post, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get],
            context.ApiHandler.Requests.Select(request => request.Method));
        Assert.All(context.ApiHandler.Requests.Skip(3).Take(3),
            request => Assert.Equal(CataloguePath, new Uri(request.RequestUri).AbsolutePath));
        Assert.Equal(SummaryPath, new Uri(context.ApiHandler.Requests[^1].RequestUri).AbsolutePath);
        Assert.Equal(2, clock.Created);
    }

    /// <summary>
    /// Plan steps 3.2.3 and 3.2.5: a saved snapshot returned immediately after the trigger
    /// renders without polling; leaving the page cancels the still-pending summary read.
    /// </summary>
    [Fact]
    public async Task Render_WhenTriggerReadFindsSnapshot_ShowsTableAndCancelsSummaryOnDispose()
    {
        var clock = new PollClock();
        var releaseSummary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var summary = new GatedSummaryContent(releaseSummary.Task, SummaryBody(usedRequestBudget: 2));
        using var context = new PlatformComponentTestContext("local-operator", null,
            _ => Catalogue(setup: true), _ => Summary(),
            _ => Json(new { Outcome = "SnapshotAlreadySaved" }), _ => Catalogue(saved: true, code: "FX"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = summary });
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();

        try
        {
            await summary.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cut.WaitForAssertion(() =>
                Assert.Contains("FX", cut.Find("[data-testid='market-categories-saved'] table").TextContent, StringComparison.Ordinal));
            await cut.InvokeAsync(cut.Instance.Dispose);
            await summary.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, clock.Created);
            Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Post, HttpMethod.Get, HttpMethod.Get],
                context.ApiHandler.Requests.Select(request => request.Method));
            Assert.Equal(SummaryPath, new Uri(context.ApiHandler.Requests[^1].RequestUri).AbsolutePath);
        }
        finally
        {
            releaseSummary.TrySetResult();
        }
    }

    /// <summary>Plan step 3.2.1: a Viewer waits without POSTing, while a privileged user with missing setup sees configuration guidance and no retry.</summary>
    [Theory]
    [InlineData("local-viewer", null, "Waiting for an operator")]
    [InlineData("local-admin", false, "Setup required")]
    [InlineData("local-operator", false, "Setup required")]
    public void Render_WithoutAdmissionEligibility_UsesReadOnlyGuidance(string user, bool? setup, string message)
    {
        using var context = new PlatformComponentTestContext(user, null, _ => Catalogue(setup: setup), _ => Summary());
        var cut = context.Render<MarketCategories>();

        cut.WaitForAssertion(() => Assert.Contains(message, cut.Find("[data-testid='market-categories-empty']").TextContent,
            StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[data-testid='market-categories-retry'], table"));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>
    /// Plan steps 3.2.2 and 3.2.5: a cap that can never cover a download needs configuration,
    /// unlike a temporarily spent cap. Viewers see waiting state without the configuration guidance.
    /// Neither state is a failure that can be retried.
    /// </summary>
    [Theory]
    [InlineData("local-operator", true, "Review and increase the approved allowance in Configuration")]
    [InlineData("local-admin", true, "Review and increase the approved allowance in Configuration")]
    [InlineData("local-viewer", true, "Waiting for an operator to complete setup.")]
    [InlineData("local-operator", false, "The download can resume when allowance is available in an eligible trading window.")]
    [InlineData("local-admin", false, "The download can resume when allowance is available in an eligible trading window.")]
    [InlineData("local-viewer", false, "Waiting for the shared daily request allowance.")]
    public async Task Render_WithSavedAllowanceWait_ShowsGuidanceForCauseAndRole(string user, bool tooSmall, string guidance)
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext(user, null,
            _ => Catalogue(tooSmall ? "WaitingForSetup" : "WaitingForAllowance", safeReason: tooSmall ? "AllowanceTooSmall" : null),
            _ => Summary());
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();

        var timer = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), timer.Delay);
        var notice = cut.Find("[data-testid='market-categories-empty']").TextContent;
        Assert.Contains(guidance, notice, StringComparison.Ordinal);
        Assert.DoesNotContain("AllowanceTooSmall", notice, StringComparison.Ordinal);
        if (tooSmall && user != "local-viewer")
        {
            Assert.Contains("A daily reset alone will not help", notice, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("Configuration", notice, StringComparison.Ordinal);
            Assert.DoesNotContain("too small", notice, StringComparison.Ordinal);
        }
        Assert.Empty(cut.FindAll("[data-testid='market-categories-retry'], table"));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>Plan step 3.2.3: a timestamped empty snapshot wins even when old failed status is present.</summary>
    [Fact]
    public void Render_WithSavedEmptyCatalogue_ShowsTheSavedTableAndDoesNotPost()
    {
        using var context = new PlatformComponentTestContext("local-operator", null,
            _ => Catalogue("Failed", setup: true, saved: true, retryEligible: true), _ => Summary());
        var cut = context.Render<MarketCategories>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='market-categories-saved'] table")));
        Assert.Empty(cut.FindAll("tbody tr, [data-testid='market-categories-retry']"));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>Plan steps 3.2.2 and 3.2.5: only an Operator may explicitly retry a safe eligible failure; ordinary visits do not retry.</summary>
    [Theory]
    [InlineData("local-operator", true, true, true)]
    [InlineData("local-admin", true, true, false)]
    [InlineData("local-viewer", true, null, false)]
    [InlineData("local-operator", false, true, false)]
    [InlineData("local-operator", true, false, false)]
    public void Render_WithFailedRequest_OnlyOffersRetryToEligibleOperator(string user, bool eligible, bool? setup, bool canRetry)
    {
        using var context = new PlatformComponentTestContext(user, null,
            _ => Catalogue("Failed", setup, retryEligible: eligible), _ => Summary(),
            _ => Json(new { Outcome = "Accepted" }), _ => Catalogue(saved: true, code: "FX"), _ => Summary(usedRequestBudget: 2));
        var cut = context.Render<MarketCategories>();

        cut.WaitForAssertion(() => Assert.Contains(setup == false ? "Setup required" : "provider timed out",
            cut.Markup, StringComparison.Ordinal));
        Assert.Equal(2, context.ApiHandler.CallCount);
        Assert.Equal(canRetry, cut.FindAll("[data-testid='market-categories-retry']").Count == 1);
        if (canRetry)
        {
            cut.Find("[data-testid='market-categories-retry']").Click();
            cut.WaitForAssertion(() =>
            {
                Assert.Contains("FX", cut.Find("table").TextContent, StringComparison.Ordinal);
                Assert.Contains("2 used of 10", cut.Find("[data-testid='market-category-collection-status']").TextContent, StringComparison.Ordinal);
            });
            var post = Assert.Single(context.ApiHandler.Requests, request => request.Method == HttpMethod.Post);
            Assert.Contains("\"retry\":true", post.Content, StringComparison.Ordinal);
            Assert.Contains($"\"failedRequestId\":{FailedRequestId}", post.Content, StringComparison.Ordinal);
            Assert.Contains($"\"expectedEnvironmentId\":\"{EnvironmentId}\"", post.Content, StringComparison.Ordinal);
        }
    }

    /// <summary>Plan step 3.2.2: a Viewer reads the saved next opening, then a terminal failure ends GET-only polling.</summary>
    [Fact]
    public async Task Poll_WithWaitingWindowAndTerminalFailure_StopsWithoutPost()
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Catalogue("WaitingForWindow"), _ => Summary(), _ => Catalogue("Failed"));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();

        var timer = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), timer.Delay);
        cut.WaitForAssertion(() => Assert.Equal(Now.AddHours(1).ToString("O"),
            cut.Find("[data-testid='market-categories-empty'] time").GetAttribute("datetime")));
        await cut.InvokeAsync(timer.Tick);

        cut.WaitForAssertion(() => Assert.Contains("provider timed out", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(1, clock.Created);
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
        Assert.Empty(cut.FindAll("[data-testid='market-categories-retry']"));
    }

    /// <summary>Plan step 3.2.5: teardown or the shell environment signal cancels an already-armed poll before another catalogue GET.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Poll_WhenPageEndsOrEnvironmentChanges_CancelsPendingTimer(bool dispose)
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Catalogue("Running"), _ => Summary(), _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();
        var timer = await clock.NextTimerAsync();

        if (dispose)
        {
            await cut.InvokeAsync(cut.Instance.Dispose);
        }
        else
        {
            var shell = context.Services.GetRequiredService<PlatformShellContextProvider>();
            await cut.InvokeAsync(shell.RefreshEnvironmentAsync);
            cut.WaitForAssertion(() => Assert.Contains("environment changed", cut.Markup, StringComparison.Ordinal));
        }

        await timer.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cut.InvokeAsync(timer.Tick);
        Assert.Single(context.ApiHandler.Requests, request => new Uri(request.RequestUri).AbsolutePath == CataloguePath);
    }

    /// <summary>Plan step 3.2.2: a changed applied ID returned by GET cannot populate the current page with another environment's rows.</summary>
    [Fact]
    public async Task Poll_WhenReadReturnsAnotherEnvironment_StopsWithoutDisplayingItsSnapshot()
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Catalogue("Running"), _ => Summary(),
            _ => Catalogue(saved: true, code: "OTHER", appliedEnvironmentId: Guid.NewGuid()));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategories>();
        var timer = await clock.NextTimerAsync();

        await cut.InvokeAsync(timer.Tick);

        cut.WaitForAssertion(() => Assert.Contains("environment changed", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("OTHER", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("table"));
        Assert.Single(context.ApiHandler.Requests, request => new Uri(request.RequestUri).AbsolutePath == SummaryPath);
        Assert.Equal(1, clock.Created);
    }

    /// <summary>Plan step 3.2.5: provider or server diagnostics do not escape a failed POST into the page.</summary>
    [Fact]
    public void Render_WhenAdmissionFails_ShowsSafeError()
    {
        using var context = new PlatformComponentTestContext("local-operator", null,
            _ => Catalogue(setup: true), _ => Summary(),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.ServiceUnavailable, new { detail = "internal diagnostic" }));
        var cut = context.Render<MarketCategories>();

        cut.WaitForAssertion(() => Assert.Contains("Unable to request the initial", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("internal diagnostic", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid='market-categories-retry']"));
        Assert.Equal(3, context.ApiHandler.CallCount);
    }

    /// <summary>Plan step 3.2.5: server-side action checks reject a forbidden POST even if the catalogue DTO looks eligible.</summary>
    [Theory]
    [InlineData("local-viewer", false)]
    [InlineData("local-viewer", true)]
    [InlineData("local-admin", true)]
    public async Task Request_WithIneligibleRole_DoesNotPostFromPresenter(string user, bool retry)
    {
        using var context = PlatformComponentTestContext.CreateServiceContext(user, null,
            _ => Catalogue(retry ? "Failed" : null, setup: true, retryEligible: retry), _ => Summary());
        var presenter = context.Services.GetRequiredService<MarketCategoriesPagePresenter>();

        await presenter.LoadAsync(CancellationToken.None);
        await presenter.RequestInitialCatalogueAsync(retry ? FailedRequestId : null, EnvironmentId, CancellationToken.None);

        Assert.Equal([HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>WI1: a stale retry response refreshes saved progress without treating it as an environment switch or posting again.</summary>
    [Fact]
    public async Task Request_WithStaleFailedRequest_UpdatesToCurrentSavedAttempt()
    {
        using var context = PlatformComponentTestContext.CreateServiceContext("local-operator", null,
            _ => Catalogue("Failed", setup: true, retryEligible: true), _ => Summary(),
            _ => Json(new { Outcome = "RetryNotAvailable" }),
            _ => Catalogue("Failed", setup: true, retryEligible: true, requestId: FailedRequestId + 1));
        var presenter = context.Services.GetRequiredService<MarketCategoriesPagePresenter>();

        await presenter.LoadAsync(CancellationToken.None);
        await presenter.RequestInitialCatalogueAsync(FailedRequestId, EnvironmentId, CancellationToken.None);
        Assert.False(presenter.IsStale);
        Assert.Null(presenter.InitialCatalogueError);
        Assert.Equal(FailedRequestId + 1, presenter.State?.InitialCatalogue?.RequestId);

        await presenter.RequestInitialCatalogueAsync(FailedRequestId, EnvironmentId, CancellationToken.None);
        Assert.Single(context.ApiHandler.Requests, request => request.Method == HttpMethod.Post);
    }

    private static HttpResponseMessage Catalogue(string? state = null, bool? setup = null, bool saved = false,
        bool retryEligible = false, string? code = null, Guid? appliedEnvironmentId = null, long requestId = FailedRequestId,
        string? safeReason = null) =>
        Json(new
        {
            Categories = code is null ? [] : new[] { new { Code = code, NonTradeable = false } },
            LastRefreshedAtUtc = saved ? Now : (DateTimeOffset?)null,
            AppliedEnvironmentId = appliedEnvironmentId ?? EnvironmentId,
            InitialCatalogueSetupReady = setup,
            InitialCatalogue = state is null ? null : new
            {
                State = state,
                UpdatedAtUtc = Now,
                NextWindowOpeningUtc = Now.AddHours(1),
                FailureDetail = "The market category provider timed out.",
                RetryEligible = retryEligible,
                RequestId = requestId,
                SafeReason = safeReason
            }
        });

    private static HttpResponseMessage Summary(int usedRequestBudget = 0, bool isDue = false, DateTimeOffset? nextWakeUpUtc = null) =>
        Json(SummaryBody(usedRequestBudget, isDue, nextWakeUpUtc));

    private static object SummaryBody(int usedRequestBudget = 0, bool isDue = false, DateTimeOffset? nextWakeUpUtc = null) =>
        new
        {
            State = "Idle",
            IsDue = isDue,
            NextWakeUpUtc = nextWakeUpUtc,
            UsedRequestBudget = usedRequestBudget,
            ApprovedDailyRequestAllowance = 10,
            Categories = Array.Empty<object>()
        };

    private static HttpResponseMessage Json(object body) => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, body);

    private sealed class GatedSummaryContent(Task release, object body) : HttpContent
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await release.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
            await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(body), cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class PollClock : TimeProvider
    {
        private readonly Channel<PollTimer> timers = Channel.CreateUnbounded<PollTimer>();
        public int Created { get; private set; }

        public async Task<PollTimer> NextTimerAsync() => await timers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new PollTimer(callback, state, dueTime);
            Created++;
            timers.Writer.TryWrite(timer);
            return timer;
        }

        public sealed class PollTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
        {
            public TimeSpan Delay => dueTime;
            public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Tick() { if (!Disposed.Task.IsCompleted) callback(state); }
            public bool Change(TimeSpan newDueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Disposed.TrySetResult();
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
