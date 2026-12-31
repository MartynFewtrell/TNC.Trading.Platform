using System.Net;
using TNC.Trading.Platform.Application.Authentication;
using TNC.Trading.Platform.Web.Authentication;

namespace TNC.Trading.Platform.Web.Components.Pages;

/// <summary>
/// Coordinates saved market-category loading and operator interest updates.
/// </summary>
internal sealed class MarketCategoriesPagePresenter(
    PlatformApiClient platformApiClient,
    PlatformOperatorContextAccessor operatorContextAccessor,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private bool isRequesting;

    public bool IsStale { get; private set; }
    public string? InitialCatalogueError { get; private set; }
    public bool CanRetry => !IsStale && !IsLoading && !isRequesting && InitialCatalogueError is null
        && State is { HasSavedSnapshot: false, AppliedEnvironmentId: { } id, InitialCatalogueSetupReady: true,
            InitialCatalogue: { State: "Failed", RetryEligible: true, RequestId: > 0 } }
        && id != Guid.Empty;
    public bool CanPoll => !IsStale && InitialCatalogueError is null
        && State is { HasSavedSnapshot: false, AppliedEnvironmentId: { } id, InitialCatalogue.State:
            "Queued" or "Running" or "WaitingForWindow" or "WaitingForAllowance" or "WaitingForSetup" }
        && id != Guid.Empty;

    /// <summary>Gets the most recently saved market-category snapshot.</summary>
    public MarketCategoriesViewModel? State { get; private set; }

    /// <summary>Gets the current load failure message.</summary>
    public string? Error { get; private set; }

    /// <summary>Gets whether the initial snapshot is being loaded.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>Gets the safe SQL-only collection status.</summary>
    public MarketCategoryInstrumentCollectionStatusViewModel? CollectionStatus { get; private set; }

    /// <summary>Gets a safe collector status read error without hiding the saved categories.</summary>
    public string? CollectionStatusError { get; private set; }

    /// <summary>Gets the category currently being saved.</summary>
    public string? SavingInterestCategoryCode { get; private set; }

    /// <summary>Gets the most recent interest update result message.</summary>
    public string? InterestMessage { get; private set; }

    /// <summary>Gets the most recent interest update error.</summary>
    public string? InterestError { get; private set; }

    /// <summary>Loads the saved market-category snapshot.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsLoading = true;
        Error = null;
        try
        {
            var loaded = await platformApiClient.GetMarketCategoriesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            State = loaded;
            await LoadCollectionStatusAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or PlatformApiException or PlatformScopeChallengeRequiredException or InvalidOperationException)
        {
            Error = CreateErrorMessage("Unable to load market categories", exception);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public Task WaitForPollAsync(CancellationToken cancellationToken) =>
        Task.Delay(State?.InitialCatalogue?.State is "Queued" or "Running"
            ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30), clock, cancellationToken);

    public void MarkEnvironmentChanged()
    {
        IsStale = true;
        InitialCatalogueError = "The applied environment changed. Reload Market categories to continue.";
    }

    public async Task RequestInitialCatalogueAsync(long? failedRequestId, Guid? displayedEnvironmentId, CancellationToken cancellationToken)
    {
        var state = State;
        if (IsStale || IsLoading || isRequesting || state is not { HasSavedSnapshot: false, InitialCatalogueSetupReady: true,
                AppliedEnvironmentId: { } environmentId } || environmentId == Guid.Empty || environmentId != displayedEnvironmentId
            || (failedRequestId is null ? state.InitialCatalogue is not null
                : !CanRetry || state.InitialCatalogue?.RequestId != failedRequestId))
        {
            return;
        }

        isRequesting = true;
        try
        {
            var access = await operatorContextAccessor.GetCurrentAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (!access.IsAuthenticated || (failedRequestId is not null
                    ? !access.Roles.Contains(PlatformAuthenticationDefaults.Roles.Operator, StringComparer.Ordinal)
                    : !access.IsOperator))
            {
                return;
            }

            var result = await platformApiClient.RequestInitialMarketCatalogueAsync(environmentId, failedRequestId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // Only the saved GET can publish progress or the winning snapshot.
            await ReadInitialCatalogueAsync(environmentId, cancellationToken);
            if (result.Outcome == "SetupRequired" && !IsStale
                && State is { HasSavedSnapshot: false } current
                && (current.InitialCatalogue is null || current.InitialCatalogue.State == "Failed"))
            {
                State = current with { InitialCatalogueSetupReady = false };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (PlatformApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                MarkEnvironmentChanged();
            }
        }
        catch (Exception exception) when (IsFirstLoadReadFailure(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                InitialCatalogueError = "Unable to request the initial market category download. Reload Market categories to check saved progress.";
            }
        }
        finally
        {
            isRequesting = false;
        }
    }

    public async Task PollInitialCatalogueAsync(CancellationToken cancellationToken)
    {
        if (!CanPoll || State?.AppliedEnvironmentId is not { } environmentId)
        {
            return;
        }

        try
        {
            await ReadInitialCatalogueAsync(environmentId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsFirstLoadReadFailure(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                InitialCatalogueError = "Unable to read saved download progress. Reload Market categories to continue.";
            }
        }
    }

    private async Task ReadInitialCatalogueAsync(Guid expectedEnvironmentId, CancellationToken cancellationToken)
    {
        var snapshot = await platformApiClient.GetMarketCategoriesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.AppliedEnvironmentId != expectedEnvironmentId)
        {
            MarkEnvironmentChanged();
            return;
        }

        State = snapshot;
    }

    private static bool IsFirstLoadReadFailure(Exception exception) =>
        exception is HttpRequestException or PlatformApiException or PlatformScopeChallengeRequiredException
            or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException;

    /// <summary>Updates one category using the current environment-wide interest revision.</summary>
    public async Task SetInterestAsync(
        string categoryCode,
        bool interested,
        Guid? displayedEnvironmentId,
        long? displayedRevision,
        CancellationToken cancellationToken)
    {
        var state = State;
        if (IsStale || SavingInterestCategoryCode is not null
            || state?.AppliedEnvironmentId is not { } expectedEnvironmentId
            || expectedEnvironmentId == Guid.Empty
            || expectedEnvironmentId != displayedEnvironmentId
            || state.InterestRevision is not { } expectedRevision
            || expectedRevision != displayedRevision)
        {
            return;
        }

        var category = state.Categories.FirstOrDefault(
            item => string.Equals(item.Code, categoryCode, StringComparison.Ordinal));
        if (category is null || category.Interested == interested)
        {
            return;
        }

        SavingInterestCategoryCode = categoryCode;
        InterestError = null;
        InterestMessage = null;
        try
        {
            var revision = await platformApiClient.UpdateMarketCategoryInterestAsync(
                categoryCode,
                interested,
                expectedRevision,
                expectedEnvironmentId,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            State = state with
            {
                InterestRevision = revision,
                Categories = state.Categories
                    .Select(item => string.Equals(item.Code, categoryCode, StringComparison.Ordinal)
                        ? item with { Interested = interested }
                        : item)
                    .ToArray()
            };
            InterestMessage = $"Interest saved for {categoryCode}.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (PlatformApiException exception) when (exception.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            InterestError = "Interest changed elsewhere or the applied environment changed. Reload the categories before saving another change.";
        }
        catch (Exception exception) when (exception is HttpRequestException or PlatformApiException or PlatformScopeChallengeRequiredException or InvalidOperationException)
        {
            InterestError = CreateErrorMessage("Unable to save category interest", exception);
        }
        finally
        {
            SavingInterestCategoryCode = null;
        }
    }

    /// <summary>Reads the schedule and quota without changing the saved catalogue.</summary>
    public async Task LoadCollectionStatusAsync(CancellationToken cancellationToken)
    {
        if (IsStale || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        CollectionStatusError = null;
        try
        {
            var status = await platformApiClient.GetInstrumentCollectionStatusAsync(cancellationToken);
            if (!IsStale && !cancellationToken.IsCancellationRequested)
            {
                CollectionStatus = status;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsFirstLoadReadFailure(exception))
        {
            if (!IsStale && !cancellationToken.IsCancellationRequested)
            {
                CollectionStatus = null;
                CollectionStatusError = CreateErrorMessage("Unable to load collector status", exception);
            }
        }
    }

    private static string CreateErrorMessage(string fallback, Exception exception) =>
        string.IsNullOrWhiteSpace(exception.Message) ? $"{fallback}." : $"{fallback}. {exception.Message}";
}
