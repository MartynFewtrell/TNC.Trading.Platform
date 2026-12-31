using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using TNC.Trading.Platform.Application.Authentication;
using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategories;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Api.Features.Platform;

internal static class MarketCategoryInstrumentEndpoints
{
    private const string CursorPurpose = "TNC.Trading.Platform.MarketCategoryInstrumentCursor.v1";

    public static void Map(RouteGroupBuilder platform)
    {
        platform.MapGet("/market-categories", GetMarketCategoriesAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Viewer)
            .WithName("GetMarketCategoriesWithInterest")
            .WithSummary("Get saved market categories and instrument collection status.")
            .WithDescription("Returns the applied environment's saved categories, operator interest and saved collection and first-load status without calling IG.")
            .Produces<MarketCategoriesResponse>()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        platform.MapPost("/market-categories/initial-catalogue", RequestInitialCatalogueAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Operator)
            .WithName("RequestInitialMarketCatalogue")
            .WithSummary("Queue the first catalogue download for the applied environment.")
            .WithDescription("Does not call IG. Operators and Administrators may trigger; explicit retry requires the Operator role and the displayed failed request ID.")
            .Produces<InitialMarketCatalogueAdmissionResponse>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        platform.MapPost("/market-categories/refresh", RefreshMarketCategoriesAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Operator)
            .WithName("RefreshMarketCategories")
            .WithSummary("Refresh saved market categories during the active schedule.")
            .WithDescription("Refreshes the saved category catalogue only while the applied environment's trading schedule is active.")
            .Produces<MarketCategoriesResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);
        platform.MapGet("/market-categories/{categoryCode}/instruments", GetInstrumentPageAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Viewer)
            .WithName("GetMarketCategoryInstruments")
            .WithSummary("Browse a saved market-category instrument snapshot.")
            .WithDescription("Reads a versioned SQL snapshot using an opaque forward-only cursor; it never calls IG.")
            .Produces<MarketCategoryInstrumentPageResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        platform.MapGet("/instrument-collection/status", GetCollectionStatusAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Viewer)
            .WithName("GetInstrumentCollectionStatus")
            .WithSummary("Get the applied environment's instrument collection status.")
            .WithDescription("Returns persisted collector progress, budget, safe failure state, and the next schedule wake-up.")
            .Produces<MarketCategoryInstrumentStatusResponse>()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        platform.MapPost("/market-categories/{categoryCode}/instruments/collection", RequestCollectionAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Operator)
            .WithName("RequestMarketCategoryInstrumentCollection")
            .WithSummary("Queue a preview or explicitly retry a failed market-category collection.")
            .WithDescription("Returns saved collection state; the handler never calls IG or spends allowance.")
            .Produces<MarketCategoryCollectionCommandResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        platform.MapPut("/market-categories/{categoryCode}/interest", UpdateInterestAsync)
            .RequireAuthorization(PlatformAuthenticationDefaults.Policies.Operator)
            .WithName("UpdateMarketCategoryInterest")
            .WithSummary("Update an operator's shared interest in a current market category.")
            .WithDescription("Uses the supplied environment-wide interest revision for optimistic concurrency and does not call IG.")
            .Produces<UpdateMarketCategoryInterestHttpResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> GetMarketCategoriesAsync(
        ClaimsPrincipal user,
        GetMarketCategoriesWithInterestHandler handler,
        CancellationToken cancellationToken)
    {
        try
        {
            var includeSetup = user.IsInRole(PlatformAuthenticationDefaults.Roles.Operator)
                || user.IsInRole(PlatformAuthenticationDefaults.Roles.Administrator);
            var result = await handler.HandleAsync(new GetMarketCategoriesWithInterestRequest(includeSetup), cancellationToken)
                .ConfigureAwait(false);
            return result.IsAvailable
                ? TypedResults.Ok(result.ToResponse())
                : TypedResults.Problem(
                    "The applied market-data environment is unavailable.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (InvalidOperationException)
        {
            return TypedResults.Problem(
                "Saved market-category status is unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    internal static async Task<IResult> RequestInitialCatalogueAsync(
        InitialMarketCatalogueHttpRequest request,
        ClaimsPrincipal user,
        RequestInitialMarketCatalogueHandler handler,
        CancellationToken cancellationToken)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return TypedResults.Unauthorized();
        }

        var isOperator = user.IsInRole(PlatformAuthenticationDefaults.Roles.Operator);
        if (!isOperator && (request.Retry || !user.IsInRole(PlatformAuthenticationDefaults.Roles.Administrator)))
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request.ExpectedEnvironmentId == Guid.Empty)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.ExpectedEnvironmentId)] = ["Expected environment ID is required."]
            });
        }

        if (request.Retry ? request.FailedRequestId is null or <= 0 : request.FailedRequestId is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.FailedRequestId)] = ["A positive failed request ID is required for retry only."]
            });
        }

        try
        {
            var result = await handler.HandleAsync(request.ExpectedEnvironmentId, request.FailedRequestId, cancellationToken)
                .ConfigureAwait(false);
            return result.Outcome == InitialMarketCatalogueAdmissionOutcome.EnvironmentUnavailable
                ? MarketCategoryInstrumentEndpointMapping.EnvironmentChanged()
                : TypedResults.Ok(new InitialMarketCatalogueAdmissionResponse(result.Outcome.ToString(),
                    result.Status.ToResponse()));
        }
        catch (InvalidOperationException)
        {
            return TypedResults.Problem("The initial catalogue request is unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> RefreshMarketCategoriesAsync(
        RefreshMarketCategoriesManuallyHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new RefreshMarketCategoriesManuallyRequest(), cancellationToken).ConfigureAwait(false);
        return result.ToHttpResult();
    }

    private static async Task<IResult> GetInstrumentPageAsync(
        string categoryCode,
        int? pageSize,
        string? cursor,
        IDataProtectionProvider dataProtectionProvider,
        GetMarketCategoryInstrumentPageHandler handler,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var size = pageSize ?? 50;
        if (size is < 1 or > 100)
        {
            errors[nameof(pageSize)] = ["Page size must be between 1 and 100."];
        }

        if (string.IsNullOrWhiteSpace(categoryCode)
            || categoryCode.Length > 128
            || categoryCode.Any(char.IsControl))
        {
            errors[nameof(categoryCode)] = ["Category code is invalid."];
        }

        var protector = dataProtectionProvider.CreateProtector(CursorPurpose);
        InstrumentPageCursor? decodedCursor = null;
        if (cursor is not null)
        {
            try
            {
                decodedCursor = JsonSerializer.Deserialize<InstrumentPageCursor>(protector.Unprotect(cursor));
                if (decodedCursor is null
                    || decodedCursor.SnapshotVersion < 1
                    || string.IsNullOrWhiteSpace(decodedCursor.CategoryCode)
                    || decodedCursor.CategoryCode.Length > 128
                    || string.IsNullOrWhiteSpace(decodedCursor.BrokerEnvironment)
                    || string.IsNullOrWhiteSpace(decodedCursor.AfterEpic)
                    || decodedCursor.AfterEpic.Length > 64
                    || decodedCursor.AfterEpic.Any(char.IsControl)
                    || !Enum.TryParse<BrokerEnvironmentKind>(decodedCursor.BrokerEnvironment, true, out _))
                {
                    errors[nameof(cursor)] = ["Cursor is invalid."];
                }
            }
            catch (CryptographicException)
            {
                errors[nameof(cursor)] = ["Cursor is invalid."];
            }
            catch (JsonException)
            {
                errors[nameof(cursor)] = ["Cursor is invalid."];
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await handler.HandleAsync(
            new(
                categoryCode,
                size,
                decodedCursor?.SnapshotVersion,
                decodedCursor?.CategoryCode,
                decodedCursor?.AfterEpic,
                decodedCursor?.BrokerEnvironment),
            cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            MarketCategoryInstrumentPageReadStatus.CategoryNotFound => TypedResults.Problem(
                "The requested market category does not exist in the saved catalogue.",
                statusCode: StatusCodes.Status404NotFound),
            MarketCategoryInstrumentPageReadStatus.StaleCursor => TypedResults.Problem(
                "The instrument snapshot changed; restart browsing from the first page.",
                statusCode: StatusCodes.Status409Conflict),
            MarketCategoryInstrumentPageReadStatus.AppliedEnvironmentUnavailable => TypedResults.Problem(
                "The applied market-data environment is unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable),
            MarketCategoryInstrumentPageReadStatus.SnapshotUnavailable => TypedResults.Problem(
                "The saved instrument snapshot is temporarily unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable),
            MarketCategoryInstrumentPageReadStatus.NeverCollected => TypedResults.Ok(
                new MarketCategoryInstrumentPageResponse(
                    "NeverCollected",
                    categoryCode,
                    null,
                    null,
                    [],
                    null,
                    result.AppliedEnvironmentId,
                    result.Saved?.Interested ?? false,
                    result.Saved?.Request.ToResponse())),
            MarketCategoryInstrumentPageReadStatus.Page when result.Page is { } page && result.BrokerEnvironment is { } environment =>
                TypedResults.Ok(page.ToResponse(categoryCode, environment, protector) with
                {
                    AppliedEnvironmentId = result.AppliedEnvironmentId,
                    Interested = result.Saved?.Interested ?? false,
                    Request = result.Saved?.Request.ToResponse()
                }),
            _ => throw new InvalidOperationException("Unknown market-category instrument page result.")
        };
    }

    private static async Task<IResult> RequestCollectionAsync(
        string categoryCode,
        MarketCategoryCollectionHttpRequest request,
        ClaimsPrincipal user,
        RequestMarketCategoryInstrumentCollectionHandler handler,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(categoryCode) || categoryCode.Length > 128 || categoryCode.Any(char.IsControl))
        {
            errors[nameof(categoryCode)] = ["Category code is invalid."];
        }

        if (request.ExpectedEnvironmentId == Guid.Empty)
        {
            errors[nameof(request.ExpectedEnvironmentId)] = ["Expected environment ID is required."];
        }

        switch (request.Intent)
        {
            case "Preview" when request.FailedRequestId is not null:
                errors[nameof(request.FailedRequestId)] = ["Preview cannot specify a failed request ID."];
                break;
            case "Retry" when request.FailedRequestId is null or <= 0:
                errors[nameof(request.FailedRequestId)] = ["Retry requires a positive failed request ID."];
                break;
            case not ("Preview" or "Retry"):
                errors[nameof(request.Intent)] = ["Intent must be Preview or Retry."];
                break;
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await handler.HandleAsync(categoryCode, request.ExpectedEnvironmentId, request.FailedRequestId,
            GetRequestActor(user), cancellationToken).ConfigureAwait(false);
        return result.ToHttpResult();
    }

    private static async Task<IResult> GetCollectionStatusAsync(
        GetMarketCategoryInstrumentStatusHandler handler,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await handler.HandleAsync(new GetMarketCategoryInstrumentStatusRequest(), cancellationToken)
                .ConfigureAwait(false);
            return TypedResults.Ok(result.ToResponse());
        }
        catch (InvalidOperationException)
        {
            return TypedResults.Problem(
                "Instrument collection status is unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> UpdateInterestAsync(
        string categoryCode,
        UpdateMarketCategoryInterestHttpRequest request,
        ClaimsPrincipal user,
        UpdateMarketCategoryInterestHandler handler,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(categoryCode)
            || categoryCode.Length > 128
            || categoryCode.Any(char.IsControl)
            || request.ExpectedRevision < 0
            || request.ExpectedEnvironmentId == Guid.Empty)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(categoryCode)] = string.IsNullOrWhiteSpace(categoryCode)
                    || categoryCode.Length > 128
                    || categoryCode.Any(char.IsControl)
                    ? ["Category code is invalid."]
                    : [],
                [nameof(request.ExpectedRevision)] = request.ExpectedRevision < 0
                    ? ["Expected revision must be non-negative."]
                    : [],
                [nameof(request.ExpectedEnvironmentId)] = request.ExpectedEnvironmentId == Guid.Empty
                    ? ["Expected environment ID is invalid."]
                    : []
            }.Where(item => item.Value.Length > 0).ToDictionary(item => item.Key, item => item.Value));
        }

        var result = await handler.HandleAsync(
            new(categoryCode, request.Interested, request.ExpectedRevision, request.ExpectedEnvironmentId, GetRequestActor(user)),
            cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            UpdateMarketCategoryInterestStatus.Saved =>
                TypedResults.Ok(new UpdateMarketCategoryInterestHttpResponse(result.Revision!.Value)),
            UpdateMarketCategoryInterestStatus.CategoryNotFound => TypedResults.Problem(
                "The requested market category does not exist in the saved catalogue.",
                statusCode: StatusCodes.Status404NotFound),
            UpdateMarketCategoryInterestStatus.RevisionConflict => TypedResults.Problem(
                "The category interest set changed; reload it before saving.",
                statusCode: StatusCodes.Status409Conflict),
            UpdateMarketCategoryInterestStatus.EnvironmentChanged => MarketCategoryInstrumentEndpointMapping.EnvironmentChanged(),
            UpdateMarketCategoryInterestStatus.AppliedEnvironmentUnavailable => TypedResults.Problem(
                "The applied market-data environment is unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => throw new InvalidOperationException("Unknown market-category interest result.")
        };
    }

    private static string GetRequestActor(ClaimsPrincipal user)
    {
        var actor = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        return !string.IsNullOrWhiteSpace(actor) && actor.Length <= 256 ? actor : "operator";
    }
}
