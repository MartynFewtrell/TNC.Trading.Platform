using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.Features.MarketCategories;

internal sealed class GetMarketCategoriesWithInterestHandler(
    IAppliedBrokerEnvironmentContextResolver appliedEnvironmentResolver,
    IMarketCategorySnapshotStore categorySnapshotStore,
    IMarketCategoryInstrumentInterestReader interestReader,
    IMarketCategoryInstrumentStatusReader statusReader,
    PlatformConfigurationService configurationService,
    TradingScheduleGate scheduleGate,
    TimeProvider timeProvider,
    IMarketCategoryInstrumentCollectionRequestStore requestStore,
    IInitialMarketCatalogueRequestStore initialCatalogueStore,
    InitialMarketCatalogueSetup initialSetup)
{
    public async Task<GetMarketCategoriesWithInterestResponse> HandleAsync(
        GetMarketCategoriesWithInterestRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (!MarketCategoryInstrumentEnvironment.TryGetSupported(applied, out var environment))
        {
            return new(false, null, null, 0, [], null);
        }

        var schedule = await configurationService.ReadTradingScheduleAsync(cancellationToken).ConfigureAwait(false);
        var tradingDay = scheduleGate.GetTradingDay(schedule, timeProvider.GetUtcNow());
        var id = applied.BrokerEnvironmentId;
        var categorySnapshot = await categorySnapshotStore.GetAsync(id, cancellationToken).ConfigureAwait(false);
        var interest = await interestReader.ReadAsync(id, environment, cancellationToken).ConfigureAwait(false);
        var status = await statusReader.ReadAsync(id, environment, tradingDay, cancellationToken).ConfigureAwait(false);
        var saved = await requestStore.ReadSavedAsync(id, null, cancellationToken).ConfigureAwait(false);
        var initial = categorySnapshot is null
            ? await initialCatalogueStore.GetStatusAsync(id, cancellationToken).ConfigureAwait(false)
            : null;
        if (initial?.State == InitialMarketCatalogueState.Completed)
        {
            // Publication can commit between the snapshot and request reads. Don't stop a poll without the saved result.
            categorySnapshot = await categorySnapshotStore.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (categorySnapshot is not null)
            {
                initial = null;
            }
        }

        bool? setupReady = null;
        if (request.IncludeInitialSetupReadiness && categorySnapshot is null
            && (initial is null || initial.State == InitialMarketCatalogueState.Failed))
        {
            setupReady = await initialSetup.ReadConfiguredFrequencyAsync(id, environment, cancellationToken)
                .ConfigureAwait(false) is not null;
        }

        return new(true, environment, categorySnapshot, interest.Revision, interest.Interests, status, id, saved,
            initial, setupReady);
    }
}
