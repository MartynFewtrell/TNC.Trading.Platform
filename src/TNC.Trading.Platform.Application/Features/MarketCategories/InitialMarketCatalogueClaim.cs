namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed record InitialMarketCatalogueClaim(
    Guid BrokerEnvironmentId, long RequestId, Guid Fence, DateTimeOffset ExpiresAtUtc);
