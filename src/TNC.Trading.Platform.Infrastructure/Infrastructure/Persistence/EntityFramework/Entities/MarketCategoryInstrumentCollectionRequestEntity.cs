using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

namespace TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework.Entities;

internal sealed class MarketCategoryInstrumentCollectionRequestEntity
{
    public long RequestId { get; set; }
    public Guid BrokerEnvironmentId { get; set; }
    public string CategoryCode { get; set; } = string.Empty;
    public MarketCategoryInstrumentRequestSource Source { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public string? RequestedBy { get; set; }
    public MarketCategoryInstrumentRequestState State { get; set; }
    public DateTimeOffset EligibleAtUtc { get; set; }
    public Guid? LeaseOwner { get; set; }
    public long LeaseFence { get; set; }
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public int TransientFailureCount { get; set; }
    public string? SafeReason { get; set; }
    public int? DiscoveredPageCount { get; set; }
    public Guid? ResultCollectionId { get; set; }
    public DateTimeOffset? CatalogueRemovedAtUtc { get; set; }
}
