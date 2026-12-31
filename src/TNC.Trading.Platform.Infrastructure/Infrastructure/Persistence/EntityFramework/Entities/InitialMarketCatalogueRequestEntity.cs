using TNC.Trading.Platform.Application.Features.MarketCategories;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

internal sealed class InitialMarketCatalogueRequestEntity
{
    public long RequestId { get; set; }
    public Guid BrokerEnvironmentId { get; set; }
    public InitialMarketCatalogueState State { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? NextWindowOpeningUtc { get; set; }
    public MarketCategoriesFailureCategory? Failure { get; set; }
    public Guid? LeaseFence { get; set; }
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }
}
