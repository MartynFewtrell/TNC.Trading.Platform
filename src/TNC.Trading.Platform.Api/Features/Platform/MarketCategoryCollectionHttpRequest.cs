using System.Text.Json.Serialization;

namespace TNC.Trading.Platform.Api.Features.Platform;

internal sealed record MarketCategoryCollectionHttpRequest
{
    [JsonRequired]
    public required string Intent { get; init; }
    [JsonRequired]
    public required Guid ExpectedEnvironmentId { get; init; }
    public long? FailedRequestId { get; init; }
}
