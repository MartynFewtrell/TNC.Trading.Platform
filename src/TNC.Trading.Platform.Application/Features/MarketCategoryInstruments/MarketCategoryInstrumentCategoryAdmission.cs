namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal enum MarketCategoryInstrumentCategoryAdmissionKind { Unavailable, Acquired, Contended, Covered }

internal sealed record MarketCategoryInstrumentCategoryAdmission(
    MarketCategoryInstrumentCategoryAdmissionKind Kind,
    int? Attempt = null,
    Guid? EnvironmentId = null);
