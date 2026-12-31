using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Api.Features.Platform;

internal static class MarketCategoryInstrumentEndpointMapping
{
    private static readonly HashSet<string> SafeReasons = new(
        [.. Enum.GetNames<MarketCategoryInstrumentFailureCategory>(), "WindowClosed", "FullWindowExceeded", "CatalogueChanged"],
        StringComparer.Ordinal);

    public static MarketCategorySavedRequestResponse? ToResponse(this MarketCategoryInstrumentSavedRequest? request) =>
        request is null ? null : new(
            request.State.ToString(),
            request.SafeReason is { } reason && SafeReasons.Contains(reason) ? reason
                : request.State == MarketCategoryInstrumentRequestState.Failed ? "CollectionFailed" : null,
            request.NextEligibleAtUtc,
            request.RetryRequestId.HasValue,
            request.RetryRequestId);

    public static IResult ToHttpResult(this MarketCategoryInstrumentCollectionCommandResult result) => result.Status switch
    {
        MarketCategoryInstrumentCollectionCommandStatus.Saved when result.Saved is { } saved
            && result.AppliedEnvironmentId is { } id =>
            TypedResults.Ok(new MarketCategoryCollectionCommandResponse(saved.SnapshotVersion.HasValue ? "Complete" : "NeverCollected",
                saved.CategoryCode, saved.SnapshotVersion, saved.LastRetrievedAtUtc, id, saved.Interested, saved.Request.ToResponse())),
        MarketCategoryInstrumentCollectionCommandStatus.CategoryNotFound => TypedResults.Problem(
            "The requested market category does not exist in the saved catalogue.",
            statusCode: StatusCodes.Status404NotFound),
        MarketCategoryInstrumentCollectionCommandStatus.RetryIneligible => TypedResults.Problem(
            "The collection request is not eligible for retry; reload its saved status.",
            statusCode: StatusCodes.Status409Conflict),
        MarketCategoryInstrumentCollectionCommandStatus.EnvironmentChanged => EnvironmentChanged(),
        MarketCategoryInstrumentCollectionCommandStatus.AppliedEnvironmentUnavailable => TypedResults.Problem(
            "The applied market-data environment is unavailable.",
            statusCode: StatusCodes.Status503ServiceUnavailable),
        _ => throw new InvalidOperationException("Unknown market-category collection command result.")
    };

    public static IResult EnvironmentChanged() => TypedResults.Problem(
        "The applied market-data environment changed; reload before making changes.",
        statusCode: StatusCodes.Status409Conflict);

    public static MarketCategoryInstrumentPageResponse ToResponse(
        this MarketCategoryInstrumentSnapshotPage page,
        string categoryCode,
        TNC.Trading.Platform.Application.Configuration.BrokerEnvironmentKind environment,
        IDataProtector protector)
    {
        var nextCursor = page.NextEpic is null
            ? null
            : protector.Protect(JsonSerializer.Serialize(new InstrumentPageCursor(
                environment.ToString(),
                categoryCode,
                page.SnapshotVersion,
                page.NextEpic)));
        return new(
            "Complete",
            categoryCode,
            page.SnapshotVersion,
            page.LastRetrievedAtUtc,
            page.Instruments.Select(instrument => new MarketCategoryInstrumentResponse(
                instrument.Epic,
                instrument.InstrumentName,
                instrument.InstrumentType,
                instrument.UnderlyingName,
                instrument.Expiry,
                instrument.LotSize,
                instrument.OtcTradeable,
                instrument.ScalingFactor,
                instrument.ExpiryTimestamp,
                instrument.MarketStatus,
                instrument.DelayTime,
                instrument.Bid,
                instrument.Offer,
                instrument.High,
                instrument.Low,
                instrument.NetChange,
                instrument.PercentageChange,
                instrument.UpdateTime,
                instrument.Popularity)).ToArray(),
            nextCursor);
    }

    public static MarketCategoryInstrumentStatusResponse ToResponse(
        this GetMarketCategoryInstrumentStatusResponse response)
    {
        var status = response.CollectionStatus;
        return new(
            response.IsAvailable ? "Available" : "Paused",
            response.BrokerEnvironment?.ToString(),
            response.TradingDay,
            response.IsDue,
            response.CurrentSlot,
            response.NextWakeUpUtc,
            response.PauseReason,
            status?.LastCategoryRefreshAtUtc,
            status?.LastCompletedSlot,
            status?.CycleOutcome,
            status?.CategoryPrerequisiteOutcome,
            status?.SafeCategoryFailure,
            status?.UsedRequestBudget ?? 0,
            status?.ApprovedDailyRequestAllowance,
            status?.Categories.Select(category => new MarketCategoryCollectionStatusResponse(
                category.CategoryCode,
                category.LastSuccessfulCollectionAtUtc,
                category.Attempts,
                category.Outcome,
                category.SafeFailure)).ToArray() ?? []);
    }
}
