using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TNC.Trading.Platform.Web.Components.Pages;

namespace TNC.Trading.Platform.Web.UnitTests;

public sealed class MarketCategoryInstrumentsTests
{
    private static readonly DateTimeOffset SnapshotTime = new(2026, 9, 25, 9, 34, 47, TimeSpan.Zero);
    private static readonly Guid EnvironmentId = Guid.Parse("04bc6313-6485-4367-a618-ebff1a0bd70d");

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, step 3.
    /// Verifies: a saved page renders the instrument fields in a tab, snapshot disclaimer, and SQL-only metadata.
    /// Expected: saved values and retrieval time are shown and every request is a GET.
    /// Why: instrument browsing must remain provider-free and clearly distinguish a stored snapshot from a live quote.
    /// </summary>
    [Fact]
    public void Render_ShouldShowSavedSnapshotAndDisclaimer_WhenInstrumentPageIsComplete()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", "EPIC-2", CreateInstrument("EPIC-1"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Saved instruments: FX", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Saved snapshot", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("not a live quote or trading instruction", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Bid", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Offer", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("FX &amp; CFD", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("10:15:00", cut.Markup, StringComparison.Ordinal);
            Assert.Equal(["FX & CFD"], cut.FindAll("[role='tab']").Select(tab => tab.TextContent.Trim()).ToArray());
            Assert.Empty(cut.FindAll("table"));
            Assert.Contains("Underlying", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
            Assert.NotEmpty(cut.FindAll(".instrument-tabs .rz-tabview"));
            Assert.Equal(2, cut.FindAll("button.platform-primary-action").Count);
            Assert.Contains("market-category-link", cut.Find("a[href='/market-categories']").ClassName, StringComparison.Ordinal);
            Assert.Contains("Page 1 of at least 2", cut.Find("nav[aria-label='Saved instrument pages']").TextContent, StringComparison.Ordinal);
            Assert.False(cut.FindAll("nav[aria-label='Saved instrument pages'] button")[1].HasAttribute("disabled"));
        });
        Assert.All(context.ApiHandler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Contains("/api/platform/market-categories/FX/instruments", context.ApiHandler.Requests[0].RequestUri, StringComparison.Ordinal);
    }

    /// <summary>
    /// Trace: Instrument drill-down date and layout request.
    /// Verifies: saved timestamps use the same local short date/time presentation as the scheduled check.
    /// Expected: the three visible times match local "g" formatting, retain machine-readable UTC values, and collection labels share a row container.
    /// Why: raw UTC strings and vertically stacked schedule metadata made the snapshot difficult to scan.
    /// </summary>
    [Fact]
    public void Render_ShouldAlignAndFormatCollectionTimes_WhenSavedSnapshotHasMetadata()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", null, CreateInstrument("EPIC-1"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() =>
        {
            var summary = cut.Find(".instrument-collection-summary");
            Assert.Contains("Last successful collection:", summary.TextContent, StringComparison.Ordinal);
            Assert.Contains("Next scheduled collection check:", summary.TextContent, StringComparison.Ordinal);
            var times = cut.FindAll("time");
            Assert.Equal(3, times.Count);
            Assert.Equal(2, summary.QuerySelectorAll("time").Length);
            Assert.All(times, time =>
            {
                Assert.Equal(SnapshotTime.ToString("O"), time.GetAttribute("datetime"));
                Assert.Equal(SnapshotTime.ToLocalTime().ToString("g"), time.TextContent);
                Assert.DoesNotContain(" UTC", time.TextContent, StringComparison.Ordinal);
            });
        });
    }

    /// <summary>
    /// Trace: Instrument drill-down tabs request.
    /// Verifies: each instrument has a named tab and switching tabs displays only its market data.
    /// Expected: the selected panel changes without loading additional API pages or rendering all 50 instruments' details.
    /// Why: tab navigation must stay usable and bounded when many instruments share a category.
    /// </summary>
    [Fact]
    public void Tabs_ShouldShowSelectedInstrumentOnly_WhenAnotherTabIsActivated()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", null,
                CreateInstrument("EPIC-1", "First market"), CreateInstrument("EPIC-2", "Second market"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() => Assert.Equal(["First market", "Second market"],
            cut.FindAll("[role='tab']").Select(tab => tab.TextContent.Trim()).ToArray()));
        Assert.Contains("Page 1 of 1", cut.Find("nav[aria-label='Saved instrument pages']").TextContent, StringComparison.Ordinal);
        Assert.True(cut.FindAll("nav[aria-label='Saved instrument pages'] button")[1].HasAttribute("disabled"));
        Assert.Contains("EPIC-1", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
        cut.FindAll("[role='tab']")[1].Click();
        Assert.Contains("EPIC-2", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("EPIC-1", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
        Assert.Equal(3, context.ApiHandler.Requests.Count);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, step 3.
    /// Verifies: server paging retains prior cursor tokens for the in-page Previous action.
    /// Expected: Next sends the opaque cursor and Previous reloads the first page with no cursor.
    /// Why: navigation must honor the API's forward-only keyset contract without downloading unbounded instrument sets.
    /// </summary>
    [Fact]
    public void Paging_ShouldUseOpaqueCursorAndReturnToPriorPage_WhenNextAndPreviousAreSelected()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", "opaque+cursor", CreateInstrument("EPIC-1"), CreateInstrument("EPIC-3"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", null, CreateInstrument("EPIC-2"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", "opaque+cursor", CreateInstrument("EPIC-1"))));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() => Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Page 1 of at least 2", cut.Find("nav[aria-label='Saved instrument pages']").TextContent, StringComparison.Ordinal);
        cut.FindAll("[role='tab']")[1].Click();
        cut.FindAll("button").Single(button => button.TextContent.Contains("Next page", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("EPIC-2", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
            Assert.Contains("Page 2 of 2", cut.Find("nav[aria-label='Saved instrument pages']").TextContent, StringComparison.Ordinal);
        });
        cut.FindAll("button").Single(button => button.TextContent.Contains("Previous page", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("EPIC-1", cut.Find("[data-testid='market-category-instrument']").TextContent, StringComparison.Ordinal);
            Assert.Contains("Page 1 of at least 2", cut.Find("nav[aria-label='Saved instrument pages']").TextContent, StringComparison.Ordinal);
        });

        Assert.Contains("cursor=opaque%2Bcursor", context.ApiHandler.Requests[3].RequestUri, StringComparison.Ordinal);
        Assert.DoesNotContain("cursor=", context.ApiHandler.Requests[4].RequestUri, StringComparison.Ordinal);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, steps 3 and 5.
    /// Verifies: a 409 during paging retains the last rendered page and offers a restart from the current snapshot.
    /// Expected: existing instruments remain visible with an accessible stale warning and Reload action.
    /// Why: a worker refresh must not blank useful saved results or permit continuing with a stale cursor.
    /// </summary>
    [Fact]
    public void Paging_ShouldRetainVisiblePage_WhenSnapshotCursorBecomesStale()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", "opaque-cursor", CreateInstrument("EPIC-1"))),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.Conflict, new { title = "Conflict", detail = "Restart browsing." }));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() => Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal));
        cut.FindAll("button").Single(button => button.TextContent.Contains("Next page", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("snapshot changed", cut.Markup, StringComparison.Ordinal);
            Assert.NotEmpty(cut.FindAll("[data-testid='market-category-instruments-reload']"));
        });
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, step 3.
    /// Verifies: failed category/status metadata reads do not hide a successfully loaded SQL instrument page.
    /// Expected: the saved instrument remains visible beside an accessible metadata warning.
    /// Why: collector telemetry must not invalidate or blank a useful versioned snapshot.
    /// </summary>
    [Fact]
    public void Render_ShouldKeepSavedPage_WhenMetadataRequestsFail()
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage("Complete", null, CreateInstrument("EPIC-1"))),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.ServiceUnavailable, new { title = "Unavailable", detail = "Category metadata unavailable." }),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.ServiceUnavailable, new { title = "Unavailable", detail = "Collection status unavailable." }));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Unable to load category details", cut.Find("[data-testid='market-category-instruments-metadata-error']").TextContent, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, step 5.
    /// Verifies: the initial Viewer route exposes an accessible loading state until its saved SQL page arrives.
    /// Expected: the loading marker is initially rendered and is replaced by the saved snapshot after the response completes.
    /// Why: slow SQL/API responses must not leave the route blank or imply that no snapshot exists.
    /// </summary>
    [Fact]
    public void Render_ShouldShowLoadingState_UntilSavedPageArrives()
    {
        var pageResponse = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new DelayedJsonContent(pageResponse.Task) },
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));

        Assert.NotEmpty(cut.FindAll("[data-testid='market-category-instruments-loading']"));
        pageResponse.SetResult(JsonSerializer.Serialize(
            CreatePage("Complete", null, CreateInstrument("EPIC-1")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='market-category-instruments-loading']"));
            Assert.Contains("EPIC-1", cut.Markup, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 6, step 3.
    /// Verifies: never-collected and successfully collected empty snapshots render distinct states.
    /// Expected: each API state has its own explanatory accessible panel.
    /// Why: absence of history is not equivalent to a complete provider response containing zero instruments.
    /// </summary>
    [Theory]
    [InlineData("NeverCollected", "market-category-instruments-never-collected", "Not collected yet")]
    [InlineData("Complete", "market-category-instruments-complete-empty", "Complete empty snapshot")]
    public void Render_ShouldDistinguishCollectionStates_WhenSnapshotHasNoRows(
        string state,
        string testId,
        string heading)
    {
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreatePage(state, null)),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateCategories()),
            _ => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, CreateStatus()));

        var cut = context.Render<MarketCategoryInstruments>(parameters =>
            parameters.Add(page => page.CategoryCode, "FX"));

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll($"[data-testid='{testId}']"));
            Assert.Contains(heading, cut.Markup, StringComparison.Ordinal);
        });
    }

    /// <summary>Plan v2 Step 3.2.1: only an interactive Operator or Administrator opening without saved data can request a preview.</summary>
    [Theory]
    [InlineData("local-operator")]
    [InlineData("local-admin")]
    public async Task Render_WhenAuthorizedAndNeverCollected_RequestsOnePreviewAndReadsSavedCompletion(string user)
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext(user, null,
            _ => Json(SavedPage()),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()),
            _ => Json(new { State = "NeverCollected", CategoryCode = "FX", AppliedEnvironmentId = EnvironmentId, Request = new { State = "Queued" } }),
            _ => Json(SavedPage("Complete", instruments: [CreateInstrument("SAVED-EPIC")])));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<MarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));

        var timer = await clock.NextTimerAsync();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("queued", cut.Find("[data-testid='instrument-collection-request'][role='status']").TextContent, StringComparison.Ordinal);
            Assert.NotEmpty(cut.FindComponents<Radzen.Blazor.RadzenProgressBarCircular>());
        });
        Assert.Equal(TimeSpan.FromSeconds(2), timer.DueTime);
        await cut.InvokeAsync(timer.Tick);
        cut.WaitForAssertion(() => Assert.Contains("SAVED-EPIC", cut.Markup, StringComparison.Ordinal));
        cut.Render(p => p.Add(page => page.CategoryCode, "FX"));

        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Post, HttpMethod.Get],
            context.ApiHandler.Requests.Select(request => request.Method));
        var post = context.ApiHandler.Requests[3];
        Assert.EndsWith("/FX/instruments/collection", post.RequestUri, StringComparison.Ordinal);
        Assert.Contains("\"intent\":\"Preview\"", post.Content, StringComparison.Ordinal);
        Assert.Contains($"\"expectedEnvironmentId\":\"{EnvironmentId}\"", post.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("failedRequestId", post.Content, StringComparison.Ordinal);
    }

    /// <summary>Plan v2 Step 3.2.1: Viewer and complete opens remain GET-only, including a complete snapshot with no instruments.</summary>
    [Theory]
    [InlineData("local-viewer", "NeverCollected", false)]
    [InlineData("local-operator", "Complete", false)]
    [InlineData("local-admin", "Complete", true)]
    public void Render_WhenPreviewIsNotApplicable_ReadsSavedStateOnly(string user, string state, bool hasInstruments)
    {
        using var context = new PlatformComponentTestContext(user, null,
            _ => Json(SavedPage(state, instruments: hasInstruments ? [CreateInstrument("EPIC-1")] : [])),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()));
        var cut = context.Render<MarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() => Assert.Contains(state == "NeverCollected" ? "Not collected yet"
            : hasInstruments ? "Saved snapshot" : "Complete empty snapshot", cut.Markup, StringComparison.Ordinal));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>Plan v2 Step 3.2.1: without the interactive after-render callback, loading an eligible page does not enqueue work.</summary>
    [Fact]
    public void Render_WhenAfterRenderIsSuppressed_ModelsPrerenderAsGetOnly()
    {
        using var context = new PlatformComponentTestContext("local-operator", null,
            _ => Json(SavedPage()), _ => Json(CreateCategories(EnvironmentId)), _ => Json(CreateStatus()));
        var cut = context.Render<NonInteractiveMarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() => Assert.Contains("Not collected yet", cut.Markup, StringComparison.Ordinal));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));
    }

    /// <summary>Plan v2 Steps 3.1.3 and 3.2.1: known failures never trigger automatic writes; only an eligible authorized click posts the failed ID.</summary>
    [Theory]
    [InlineData("local-operator", true, true)]
    [InlineData("local-admin", true, true)]
    [InlineData("local-operator", false, false)]
    [InlineData("local-viewer", true, false)]
    public void Render_WhenCollectionFailed_OffersOnlyAuthorizedExplicitRetry(string user, bool eligible, bool canRetry)
    {
        using var context = new PlatformComponentTestContext(user, null,
            _ => Json(SavedPage(request: new { State = "Failed", SafeReason = "InvalidCollection", RetryEligible = eligible, RetryRequestId = 42 })),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.Conflict,
                new { detail = "The applied market-data environment changed; reload before making changes." }));
        var cut = context.Render<MarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        cut.WaitForAssertion(() =>
            Assert.Contains("valid complete result", cut.Find("[data-testid='instrument-collection-request'][role='status']").TextContent, StringComparison.Ordinal));
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get], context.ApiHandler.Requests.Select(request => request.Method));

        var retry = cut.FindAll("button").SingleOrDefault(button => button.TextContent.Trim() == "Retry");
        Assert.Equal(canRetry, retry is not null);
        if (retry is not null)
        {
            retry.Click();
            cut.WaitForAssertion(() => Assert.Contains("environment changed", cut.Find("[data-testid='market-category-instruments-error'][role='alert']").TextContent, StringComparison.Ordinal));
            var post = Assert.Single(context.ApiHandler.Requests, request => request.Method == HttpMethod.Post);
            Assert.Contains("\"intent\":\"Retry\"", post.Content, StringComparison.Ordinal);
            Assert.Contains("\"failedRequestId\":42", post.Content, StringComparison.Ordinal);
            Assert.Contains($"\"expectedEnvironmentId\":\"{EnvironmentId}\"", post.Content, StringComparison.Ordinal);
        }
    }

    /// <summary>Plan v2 Step 3.2.2: waiting backs off and an unavailable applied environment ends polling without discarding saved rows.</summary>
    [Fact]
    public async Task Poll_WhenWaitingAndEnvironmentBecomesUnavailable_RetainsSavedSnapshotAndStops()
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-operator", null,
            _ => Json(SavedPage("Complete", request: new { State = "WaitingForWindow", NextEligibleAtUtc = SnapshotTime.AddHours(1) },
                instruments: [CreateInstrument("RETAINED-EPIC")])),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()),
            _ => PlatformWebTestData.CreateProblemResponse(HttpStatusCode.ServiceUnavailable,
                new { detail = "The applied market-data environment is unavailable." }));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<ObservedMarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        var timer = await clock.NextTimerAsync();
        cut.WaitForAssertion(() =>
            Assert.Contains("trading window", cut.Find("[data-testid='instrument-collection-request'][role='status']").TextContent, StringComparison.Ordinal));
        Assert.Empty(cut.FindComponents<Radzen.Blazor.RadzenProgressBarCircular>());
        Assert.Equal(TimeSpan.FromMinutes(1), timer.DueTime);
        await cut.InvokeAsync(timer.Tick);
        await cut.Instance.BackgroundWork.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("environment is unavailable", cut.Find("[data-testid='market-category-instruments-error'][role='alert']").TextContent, StringComparison.Ordinal);
        Assert.Contains("RETAINED-EPIC", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(4, context.ApiHandler.Requests.Count);
        Assert.All(context.ApiHandler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    /// <summary>Plan v2 Step 3.2.2: disposing a page cancels its pending poll timer before it can read again.</summary>
    [Fact]
    public async Task Poll_WhenComponentIsDisposed_CancelsPendingTimer()
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Json(SavedPage(request: new { State = "Running" })),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<ObservedMarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        var timer = await clock.NextTimerAsync();
        await cut.InvokeAsync(cut.Instance.Dispose);
        await cut.Instance.BackgroundWork.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(timer.IsDisposed);
        Assert.Equal(3, context.ApiHandler.Requests.Count);
    }

    /// <summary>Plan v2 Step 3.2.2: a matching category code in a different environment cannot replace the displayed snapshot during polling.</summary>
    [Fact]
    public async Task Poll_WhenEnvironmentStampChanges_StopsWithoutDisplayingNewEnvironmentRows()
    {
        var clock = new PollClock();
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Json(SavedPage("Complete", request: new { State = "Running" }, instruments: [CreateInstrument("ORIGINAL-EPIC")])),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()),
            _ => Json(SavedPage("Complete", request: new { State = "Running" }, instruments: [CreateInstrument("OTHER-EPIC")],
                environmentId: Guid.Parse("d77c6381-ca72-4d93-bdae-61ae92a0969d"))));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<ObservedMarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        var timer = await clock.NextTimerAsync();
        await cut.InvokeAsync(timer.Tick);
        await cut.Instance.BackgroundWork.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("environment changed", cut.Find("[data-testid='market-category-instruments-error'][role='alert']").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("OTHER-EPIC", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(4, context.ApiHandler.Requests.Count);
    }

    /// <summary>Plan v2 Step 3.2.2: a poll that returns after route navigation cannot replace the new category's page.</summary>
    [Fact]
    public async Task Poll_WhenRouteChangesDuringRead_DoesNotPublishOldSnapshot()
    {
        var clock = new PollClock();
        var responseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldResponse = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var context = new PlatformComponentTestContext("local-viewer", null,
            _ => Json(SavedPage(request: new { State = "Running" })),
            _ => Json(CreateCategories(EnvironmentId)),
            _ => Json(CreateStatus()),
            _ =>
            {
                responseStarted.SetResult();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new DelayedJsonContent(oldResponse.Task) };
            },
            _ => Json(SavedPage("Complete", categoryCode: "Indices", instruments: [CreateInstrument("NEW-EPIC")])),
            _ => Json(CreateCategories(EnvironmentId, "Indices")),
            _ => Json(CreateStatus()));
        context.Services.AddSingleton<TimeProvider>(clock);
        var cut = context.Render<ObservedMarketCategoryInstruments>(p => p.Add(page => page.CategoryCode, "FX"));
        var timer = await clock.NextTimerAsync();
        await cut.InvokeAsync(timer.Tick);
        await responseStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var oldWork = cut.Instance.BackgroundWork;

        try
        {
            cut.Render(p => p.Add(page => page.CategoryCode, "Indices"));
            cut.WaitForAssertion(() => Assert.Contains("NEW-EPIC", cut.Markup, StringComparison.Ordinal));
        }
        finally
        {
            oldResponse.SetResult(JsonSerializer.Serialize(SavedPage("Complete", instruments: [CreateInstrument("OLD-EPIC")])));
        }
        await oldWork.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("NEW-EPIC", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD-EPIC", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(7, context.ApiHandler.Requests.Count);
    }

    private static HttpResponseMessage Json(object body) => PlatformWebTestData.CreateJsonResponse(HttpStatusCode.OK, body);

    private static object SavedPage(string state = "NeverCollected", string categoryCode = "FX",
        object? request = null, object[]? instruments = null, Guid? environmentId = null) => new
    {
        State = state,
        CategoryCode = categoryCode,
        SnapshotVersion = state == "Complete" ? 5L : (long?)null,
        LastRetrievedAtUtc = state == "Complete" ? SnapshotTime : (DateTimeOffset?)null,
        Instruments = instruments ?? [],
        AppliedEnvironmentId = environmentId ?? EnvironmentId,
        Interested = false,
        Request = request
    };

    private static object CreatePage(string state, string? nextCursor, params object[] instruments) => new
    {
        State = state,
        CategoryCode = "FX",
        SnapshotVersion = state == "Complete" ? 4L : (long?)null,
        LastRetrievedAtUtc = state == "Complete" ? SnapshotTime : (DateTimeOffset?)null,
        Instruments = instruments,
        NextCursor = nextCursor
    };

    private static object CreateInstrument(string epic, string name = "FX & CFD") => new
    {
        Epic = epic,
        Name = name,
        InstrumentType = "CURRENCIES",
        UnderlyingName = "EUR/USD",
        Expiry = "-",
        LotSize = 1m,
        OtcTradeable = true,
        ScalingFactor = 1m,
        ExpiryTimestamp = (long?)null,
        MarketStatus = "TRADEABLE",
        DelayTime = 0,
        Bid = 1.1m,
        Offer = 1.2m,
        High = 1.3m,
        Low = 1.0m,
        NetChange = 0.1m,
        PercentageChange = 1m,
        UpdateTime = "10:15:00",
        Popularity = 20L
    };

    private static object CreateCategories(Guid? environmentId = null, string categoryCode = "FX") => new
    {
        Categories = new[]
        {
            new
            {
                Code = categoryCode,
                NonTradeable = false,
                Interested = true,
                LastSuccessfulCollectionAtUtc = SnapshotTime,
                Attempts = 1,
                CollectionOutcome = "Complete",
                SafeFailure = (string?)null
            }
        },
        LastRefreshedAtUtc = DateTimeOffset.UtcNow,
        InterestRevision = 1,
        AppliedEnvironmentId = environmentId,
        AppliedBrokerEnvironment = "Demo",
        DormantInterestedCategories = Array.Empty<string>()
    };

    private static object CreateStatus() => new
    {
        State = "Available",
        BrokerEnvironment = "Demo",
        TradingDay = DateOnly.FromDateTime(DateTime.UtcNow),
        IsDue = false,
        CurrentSlot = (int?)null,
        NextWakeUpUtc = SnapshotTime,
        PauseReason = (string?)null,
        LastCategoryRefreshAtUtc = DateTimeOffset.UtcNow,
        LastCompletedSlot = 0,
        CycleOutcome = "Complete",
        CategoryPrerequisiteOutcome = "Complete",
        SafeCategoryFailure = (string?)null,
        UsedRequestBudget = 1,
        ApprovedDailyRequestAllowance = 10,
        Categories = new[] { new { CategoryCode = "FX", LastSuccessfulCollectionAtUtc = DateTimeOffset.UtcNow, Attempts = 1, Outcome = "Complete", SafeFailure = (string?)null } }
    };

    public sealed class NonInteractiveMarketCategoryInstruments : MarketCategoryInstruments
    {
        protected override Task OnAfterRenderAsync(bool firstRender) => Task.CompletedTask;
    }

    public sealed class ObservedMarketCategoryInstruments : MarketCategoryInstruments
    {
        public Task BackgroundWork { get; private set; } = Task.CompletedTask;

        protected override Task OnAfterRenderAsync(bool firstRender)
        {
            var work = base.OnAfterRenderAsync(firstRender);
            if (!work.IsCompleted)
            {
                BackgroundWork = work;
            }
            return work;
        }
    }

    private sealed class PollClock : TimeProvider
    {
        private readonly Channel<PollTimer> timers = Channel.CreateUnbounded<PollTimer>();

        public override DateTimeOffset GetUtcNow() => SnapshotTime;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new PollTimer(callback, state, dueTime);
            timers.Writer.TryWrite(timer);
            return timer;
        }

        public Task<PollTimer> NextTimerAsync() => timers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public sealed class PollTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
        {
            public TimeSpan DueTime => dueTime;
            public bool IsDisposed { get; private set; }
            public void Tick() => callback(state);
            public bool Change(TimeSpan newDueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => IsDisposed = true;
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class DelayedJsonContent(Task<string> json) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            var content = Encoding.UTF8.GetBytes(await json.ConfigureAwait(false));
            await stream.WriteAsync(content).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
