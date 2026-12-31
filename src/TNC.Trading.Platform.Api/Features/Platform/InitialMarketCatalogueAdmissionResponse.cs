namespace TNC.Trading.Platform.Api.Features.Platform;

/// <summary>The outcome of the local admission check and any saved request state.</summary>
internal sealed record InitialMarketCatalogueAdmissionResponse(string Outcome, InitialMarketCatalogueStatusResponse? Status);
