namespace TNC.Trading.Platform.Web;

internal sealed record MarketCategoryCollectionCommandViewModel(
    string State,
    string CategoryCode,
    long? SnapshotVersion,
    DateTimeOffset? LastRetrievedAtUtc,
    Guid AppliedEnvironmentId,
    bool Interested,
    MarketCategorySavedRequestViewModel? Request);
