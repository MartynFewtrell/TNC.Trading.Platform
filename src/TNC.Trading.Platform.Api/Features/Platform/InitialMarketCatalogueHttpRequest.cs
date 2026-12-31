namespace TNC.Trading.Platform.Api.Features.Platform;

/// <summary>Queues work only for the environment displayed by the caller.</summary>
internal sealed record InitialMarketCatalogueHttpRequest
{
    public required Guid ExpectedEnvironmentId { get; init; }
    public bool Retry { get; init; }
    public long? FailedRequestId { get; init; }
}
