namespace TNC.Trading.Platform.Api.Features.Platform;

internal sealed record MarketCategoryCollectionCommandResponse(
    string State,
    string CategoryCode,
    long? SnapshotVersion,
    DateTimeOffset? LastRetrievedAtUtc,
    Guid AppliedEnvironmentId,
    bool Interested,
    MarketCategorySavedRequestResponse? Request);
