using System.Net;
using System.Text.Json;
using TNC.Trading.Platform.Web.Authentication;

namespace TNC.Trading.Platform.Web.Components.Pages;

internal sealed class MarketCategoryInstrumentsPagePresenter(PlatformApiClient platformApiClient, TimeProvider? timeProvider = null)
{
    private const int PageSize = 50;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly List<string?> cursors = [null];
    private int currentPageIndex;

    public MarketCategoryInstrumentPageViewModel? Page { get; private set; }
    public MarketCategoryViewModel? Category { get; private set; }
    public MarketCategoryInstrumentCollectionStatusViewModel? CollectionStatus { get; private set; }
    public string? Error { get; private set; }
    public string? MetadataError { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsStale { get; private set; }
    public bool CanPreview => !IsLoading && !IsStale && Error is null
        && Page is { State: "NeverCollected", SnapshotVersion: null, Request: null } && HasEnvironment;
    public bool CanRetry => !IsLoading && !IsStale && HasEnvironment
        && Page?.Request is { State: "Failed", RetryEligible: true, RetryRequestId: > 0 };
    public bool CanPoll => !IsStale && Error is null && HasEnvironment
        && (Page?.Request is { IsCollecting: true } or { IsWaiting: true });
    public int CurrentPageNumber => currentPageIndex + 1;
    public string PageCountDescription => HasNextPage ? $"at least {CurrentPageNumber + 1}" : CurrentPageNumber.ToString();
    public bool CanGoPrevious => !IsStale && currentPageIndex > 0;
    public bool CanGoNext => !IsStale && HasNextPage;

    private bool HasEnvironment => Page?.AppliedEnvironmentId is { } id && id != Guid.Empty;
    private bool HasNextPage => !string.IsNullOrWhiteSpace(Page?.NextCursor);

    public void Reset()
    {
        Page = null;
        Category = null;
        CollectionStatus = null;
        Error = null;
        MetadataError = null;
        IsStale = false;
        IsLoading = false;
        ResetPaging();
    }

    public void InvalidateEnvironment()
    {
        Reset();
        IsStale = true;
        Error = "The applied market-data environment changed. Reload saved instruments to continue.";
    }

    public async Task LoadAsync(string categoryCode, CancellationToken cancellationToken)
    {
        if (await LoadPageAsync(categoryCode, cursor: null, expectSameEnvironment: false, cancellationToken))
        {
            ResetPaging();
            await LoadMetadataAsync(categoryCode, cancellationToken);
        }
    }

    public async Task LoadNextAsync(string categoryCode, CancellationToken cancellationToken)
    {
        if (!CanGoNext || IsLoading)
        {
            return;
        }

        var cursor = Page!.NextCursor!;
        if (await LoadPageAsync(categoryCode, cursor, expectSameEnvironment: true, cancellationToken))
        {
            cursors.RemoveRange(currentPageIndex + 1, cursors.Count - currentPageIndex - 1);
            cursors.Add(cursor);
            currentPageIndex++;
        }
    }

    public async Task LoadPreviousAsync(string categoryCode, CancellationToken cancellationToken)
    {
        if (!CanGoPrevious || IsLoading)
        {
            return;
        }

        var previousIndex = currentPageIndex - 1;
        if (await LoadPageAsync(categoryCode, cursors[previousIndex], expectSameEnvironment: true, cancellationToken))
        {
            currentPageIndex = previousIndex;
        }
    }

    public Task WaitForPollAsync(CancellationToken cancellationToken)
    {
        var request = Page?.Request;
        var minimum = request?.IsWaiting == true ? 15 : 2;
        var secondsUntilEligible = request?.NextEligibleAtUtc is { } eligibleAt
            ? (eligibleAt - clock.GetUtcNow()).TotalSeconds : minimum;
        // Even long waits are rechecked periodically so a configuration or context change is noticed.
        return Task.Delay(TimeSpan.FromSeconds(Math.Clamp(secondsUntilEligible, minimum, 60)), clock, cancellationToken);
    }

    public Task RefreshAsync(string categoryCode, CancellationToken cancellationToken) =>
        LoadPageAsync(categoryCode, cursors[currentPageIndex], expectSameEnvironment: true, cancellationToken);

    public async Task RequestCollectionAsync(
        string categoryCode, long? failedRequestId, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested
            || (failedRequestId is null ? !CanPreview : !CanRetry || Page?.Request?.RetryRequestId != failedRequestId)
            || Page?.AppliedEnvironmentId is not { } environmentId)
        {
            return;
        }

        var refreshSnapshot = false;
        IsLoading = true;
        Error = null;
        try
        {
            var saved = await platformApiClient.RequestMarketCategoryCollectionAsync(
                categoryCode, environmentId, failedRequestId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (saved.AppliedEnvironmentId != environmentId || saved.CategoryCode != categoryCode)
            {
                InvalidateEnvironment();
                return;
            }

            refreshSnapshot = saved.State == "Complete" && saved.SnapshotVersion != Page!.SnapshotVersion;
            Page = Page! with { Interested = saved.Interested, Request = saved.Request };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsStale = exception is PlatformApiException { StatusCode: HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable };
                Error = CreateErrorMessage("Unable to request instrument collection", exception);
            }
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }

        if (refreshSnapshot && !cancellationToken.IsCancellationRequested)
        {
            await RefreshAsync(categoryCode, cancellationToken);
        }
    }

    private void ResetPaging()
    {
        cursors.Clear();
        cursors.Add(null);
        currentPageIndex = 0;
    }

    private async Task<bool> LoadPageAsync(
        string categoryCode, string? cursor, bool expectSameEnvironment, CancellationToken cancellationToken)
    {
        if (IsLoading || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        IsLoading = true;
        Error = null;
        try
        {
            var saved = await platformApiClient.GetMarketCategoryInstrumentPageAsync(categoryCode, PageSize, cursor, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (saved.CategoryCode != categoryCode
                || (expectSameEnvironment && Page?.AppliedEnvironmentId != saved.AppliedEnvironmentId))
            {
                InvalidateEnvironment();
                return false;
            }

            if (Page?.AppliedEnvironmentId != saved.AppliedEnvironmentId)
            {
                Category = null;
                CollectionStatus = null;
            }
            Page = saved;
            IsStale = false;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsStale = true;
                Error = exception is PlatformApiException { StatusCode: HttpStatusCode.Conflict }
                    ? "The saved instrument snapshot changed. Reload from the first page to continue."
                    : CreateErrorMessage("Unable to load saved instruments", exception);
            }
            return false;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private async Task LoadMetadataAsync(string categoryCode, CancellationToken cancellationToken)
    {
        MetadataError = null;
        try
        {
            var categories = await platformApiClient.GetMarketCategoriesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (categories.AppliedEnvironmentId != Page?.AppliedEnvironmentId)
            {
                InvalidateEnvironment();
                return;
            }
            Category = categories.Categories.FirstOrDefault(item => item.Code == categoryCode);
            if (Category is null)
            {
                MetadataError = "Category details are not present in the current saved catalogue.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            MetadataError = CreateErrorMessage("Unable to load category details", exception);
        }

        try
        {
            var saved = await platformApiClient.GetInstrumentCollectionStatusAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CollectionStatus = saved;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                MetadataError ??= CreateErrorMessage("Unable to load collection schedule", exception);
            }
        }
    }

    private static bool IsReadFailure(Exception exception) =>
        exception is HttpRequestException or PlatformApiException or PlatformScopeChallengeRequiredException
            or InvalidOperationException or JsonException or OperationCanceledException;

    private static string CreateErrorMessage(string fallback, Exception exception) =>
        string.IsNullOrWhiteSpace(exception.Message) ? $"{fallback}." : $"{fallback}. {exception.Message}";
}
