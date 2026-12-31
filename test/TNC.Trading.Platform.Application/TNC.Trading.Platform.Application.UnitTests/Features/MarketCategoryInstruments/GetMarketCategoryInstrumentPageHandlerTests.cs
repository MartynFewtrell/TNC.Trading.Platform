using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Application.UnitTests.Features.MarketCategoryInstruments;

public sealed class GetMarketCategoryInstrumentPageHandlerTests
{
    /// <summary>
    /// Trace: Market Category Instruments Work Item 5, step 1.
    /// Verifies: the first page uses the current saved snapshot and distinguishes a category that has never been collected.
    /// Expected: the handler reports NeverCollected while reading only the category and snapshot ports.
    /// Why: browsing must not trigger provider collection and must not confuse missing history with an empty complete snapshot.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ShouldReturnNeverCollected_WhenCurrentCategoryHasNoSnapshot()
    {
        var reader = new SnapshotReader();
        var handler = CreateHandler(reader);

        var response = await handler.HandleAsync(new("FX", 50, null, null, null, null), CancellationToken.None);

        Assert.Equal(MarketCategoryInstrumentPageReadStatus.NeverCollected, response.Status);
        Assert.Equal(1, reader.ReadCount);
        Assert.Null(reader.LastRequest?.SnapshotVersion);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 5, step 1.
    /// Verifies: a cursor bound to another category is rejected before the SQL snapshot reader is called.
    /// Expected: the handler reports StaleCursor and performs no page read.
    /// Why: opaque cursors must remain bound to their original category and must not be reusable across API resources.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ShouldRejectCursorBoundToAnotherCategory_BeforeReadingSnapshot()
    {
        var reader = new SnapshotReader();
        var handler = CreateHandler(reader);

        var response = await handler.HandleAsync(new("FX", 50, 4, "Equities", "EPIC", "Demo"), CancellationToken.None);

        Assert.Equal(MarketCategoryInstrumentPageReadStatus.StaleCursor, response.Status);
        Assert.Equal(0, reader.ReadCount);
    }

    /// <summary>
    /// Trace: Market Category Instruments Work Item 5, step 1.
    /// Verifies: a saved category can have a complete empty snapshot and a cursor cannot continue after its version is gone.
    /// Expected: a first page returns Page even when its instrument list is empty; a missing versioned page returns StaleCursor.
    /// Why: complete-empty is meaningful collection evidence, whereas a disappeared version must require restarting pagination.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ShouldDistinguishCompleteEmptyFromStaleVersion_WhenReadingPages()
    {
        var emptyPage = new MarketCategoryInstrumentSnapshotPage(5, DateTimeOffset.UtcNow, [], null);
        var reader = new SnapshotReader { Page = emptyPage };
        var handler = CreateHandler(reader);

        var firstPage = await handler.HandleAsync(new("FX", 50, null, null, null, null), CancellationToken.None);
        reader.Page = null;
        var stalePage = await handler.HandleAsync(new("FX", 50, 5, "FX", "EPIC", "Demo"), CancellationToken.None);

        Assert.Equal(MarketCategoryInstrumentPageReadStatus.Page, firstPage.Status);
        Assert.Empty(firstPage.Page!.Instruments);
        Assert.Equal(MarketCategoryInstrumentPageReadStatus.StaleCursor, stalePage.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_ShouldReturnPublishedPage_WhenCollectionSucceedsAfterFirstPageRead(bool hasLastGoodPage)
    {
        var (reader, requests, publishedPage) = CreatePublicationRace(hasLastGoodPage);
        var handler = CreateHandler(reader, requests);

        var response = await handler.HandleAsync(new("FX", 50, null, null, null, null), CancellationToken.None);

        Assert.Equal(MarketCategoryInstrumentPageReadStatus.Page, response.Status);
        Assert.Same(publishedPage, response.Page);
        Assert.Equal(MarketCategoryInstrumentRequestState.Succeeded, response.Saved?.Request?.State);
        Assert.Equal(2, reader.ReadCount);
        Assert.Equal(response.AppliedEnvironmentId, reader.LastRequest?.AppliedEnvironmentId);
        Assert.Equal(response.AppliedEnvironmentId, requests.LastEnvironmentId);
    }

    [Fact]
    public async Task HandleAsync_ShouldKeepLastGoodPageAndRunningStatus_WhenCollectionHasNotPublished()
    {
        var (reader, requests, _) = CreatePublicationRace(hasLastGoodPage: true);
        reader.AfterRead = null;
        var previousPage = reader.Page;
        var handler = CreateHandler(reader, requests);

        var response = await handler.HandleAsync(new("FX", 50, null, null, null, null), CancellationToken.None);

        Assert.Equal(MarketCategoryInstrumentPageReadStatus.Page, response.Status);
        Assert.Same(previousPage, response.Page);
        Assert.Equal(MarketCategoryInstrumentRequestState.Running, response.Saved?.Request?.State);
        Assert.Equal(1, reader.ReadCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_ShouldNotReturnOldPageWithSuccess_WhenTheFollowUpPageIsUnavailable(bool useCursor)
    {
        var (reader, requests, _) = CreatePublicationRace(hasLastGoodPage: true);
        if (!useCursor)
        {
            // Model a second snapshot change invalidating the unversioned follow-up read.
            reader.AfterRead += () => reader.Page = null;
        }
        var handler = CreateHandler(reader, requests);
        var request = useCursor
            ? new GetMarketCategoryInstrumentPageRequest("FX", 50, 5, "FX", "EPIC", "Demo")
            : new GetMarketCategoryInstrumentPageRequest("FX", 50, null, null, null, null);

        var response = await handler.HandleAsync(request, CancellationToken.None);

        Assert.Equal(useCursor ? MarketCategoryInstrumentPageReadStatus.StaleCursor
            : MarketCategoryInstrumentPageReadStatus.SnapshotUnavailable, response.Status);
        Assert.Null(response.Page);
        Assert.Null(response.Saved);
        Assert.Equal(2, reader.ReadCount);
        Assert.Equal(request.CursorSnapshotVersion, reader.LastRequest?.SnapshotVersion);
        Assert.Equal(request.CursorAfterEpic, reader.LastRequest?.AfterEpic);
    }

    private static (SnapshotReader Reader, RequestStore Requests, MarketCategoryInstrumentSnapshotPage PublishedPage)
        CreatePublicationRace(bool hasLastGoodPage)
    {
        var now = DateTimeOffset.UtcNow;
        var reader = new SnapshotReader { Page = hasLastGoodPage ? new(5, now, [], "EPIC") : null };
        var requests = new RequestStore
        {
            Saved = new("FX", true, reader.Page?.SnapshotVersion, reader.Page?.LastRetrievedAtUtc,
                new(MarketCategoryInstrumentRequestState.Running, null, null, null))
        };
        var publishedPage = new MarketCategoryInstrumentSnapshotPage(hasLastGoodPage ? 6 : 1, now.AddSeconds(1), [], null);
        reader.AfterRead = () =>
        {
            reader.Page = publishedPage;
            requests.Saved = new("FX", true, publishedPage.SnapshotVersion, publishedPage.LastRetrievedAtUtc,
                new(MarketCategoryInstrumentRequestState.Succeeded, null, null, null));
        };
        return (reader, requests, publishedPage);
    }

    private static GetMarketCategoryInstrumentPageHandler CreateHandler(SnapshotReader reader, RequestStore? requests = null) =>
        new(
            new AppliedEnvironmentResolver(),
            new CategoryStore(),
            reader,
            requests);

    private sealed class AppliedEnvironmentResolver : IAppliedBrokerEnvironmentContextResolver
    {
        public Task<AppliedBrokerEnvironmentContext?> ResolveAppliedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<AppliedBrokerEnvironmentContext?>(new(
                Guid.NewGuid(),
                "IG",
                "Demo",
                "Active",
                "Available",
                "IgDemo",
                true,
                true));

        public Task<AppliedBrokerEnvironmentContext?> ResolveAsync(Guid brokerEnvironmentId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class CategoryStore : IMarketCategorySnapshotStore
    {
        public Task<MarketCategorySnapshot?> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult<MarketCategorySnapshot?>(new([new("FX", false)], DateTimeOffset.UtcNow, 1));

        public Task<MarketCategorySnapshot> ReplaceAsync(MarketCategorySnapshot snapshot, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class SnapshotReader : IMarketCategoryInstrumentSnapshotReader
    {
        public int ReadCount { get; private set; }
        public MarketCategoryInstrumentSnapshotPageRequest? LastRequest { get; private set; }
        public MarketCategoryInstrumentSnapshotPage? Page { get; set; }
        public Action? AfterRead { get; set; }

        public Task<MarketCategoryInstrumentSnapshotPage?> ReadPageAsync(
            MarketCategoryInstrumentSnapshotPageRequest request,
            CancellationToken cancellationToken)
        {
            ReadCount++;
            LastRequest = request;
            var page = Page;
            var afterRead = AfterRead;
            AfterRead = null;
            afterRead?.Invoke();
            return Task.FromResult(request.SnapshotVersion is null || page?.SnapshotVersion == request.SnapshotVersion
                ? page : null);
        }
    }

    private sealed class RequestStore : IMarketCategoryInstrumentCollectionRequestStore
    {
        public required MarketCategoryInstrumentSavedStatus Saved { get; set; }
        public Guid? LastEnvironmentId { get; private set; }

        public Task<IReadOnlyList<MarketCategoryInstrumentSavedStatus>> ReadSavedAsync(
            Guid environmentId, string? categoryCode, CancellationToken cancellationToken)
        {
            LastEnvironmentId = environmentId;
            Assert.Equal("FX", categoryCode);
            return Task.FromResult<IReadOnlyList<MarketCategoryInstrumentSavedStatus>>([Saved]);
        }

        public Task<MarketCategoryInstrumentCollectionCommandResult> RequestCollectionAsync(
            Guid environmentId, BrokerEnvironmentKind environment, string categoryCode, long? failedRequestId,
            string requestedBy, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MarketCategoryInstrumentQueuedRequest?> EnqueuePreviewAsync(Guid environmentId,
            BrokerEnvironmentKind environment, string categoryCode, string requestedBy, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MarketCategoryInstrumentQueuedRequest?> RetryAsync(Guid environmentId, BrokerEnvironmentKind environment,
            string categoryCode, long failedRequestId, string requestedBy, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(Guid environmentId, BrokerEnvironmentKind environment, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MarketCategoryInstrumentRequestClaim?> ClaimAsync(Guid environmentId, BrokerEnvironmentKind environment,
            Guid owner, TimeSpan leaseDuration, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MarketCategoryInstrumentRequestClaim?> RenewAsync(MarketCategoryInstrumentRequestClaim claim,
            TimeSpan leaseDuration, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> RecordPageCountAsync(MarketCategoryInstrumentRequestClaim claim, int pageCount,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> ReleaseAsync(MarketCategoryInstrumentRequestClaim claim, MarketCategoryInstrumentRequestState state,
            DateTimeOffset eligibleAtUtc, string? safeReason, CancellationToken cancellationToken,
            bool recordTransientFailure = false) => throw new NotSupportedException();
    }
}
