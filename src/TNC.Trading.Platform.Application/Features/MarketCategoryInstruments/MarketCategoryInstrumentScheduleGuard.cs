using TNC.Trading.Platform.Application.Configuration;
using TNC.Trading.Platform.Application.Services;

namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

internal sealed class MarketCategoryInstrumentScheduleGuard(
    PlatformConfigurationService configurationService,
    IAppliedBrokerEnvironmentContextResolver appliedEnvironmentResolver,
    IMarketCategoryInstrumentFrequencyReader frequencyReader,
    MarketCategoryInstrumentSchedulePolicy schedulePolicy,
    IMarketCategoryInstrumentClock clock) : IMarketCategoryInstrumentScheduleGuard
{
    public async Task<bool> IsStillActiveAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken)
    {
        if (context.ScheduleRevision <= 0
            || context.ScheduleCancellationToken.IsCancellationRequested
            || context.ScheduleWindowEndUtc is { } windowEnd && clock.GetUtcNow().ToUniversalTime() >= windowEnd)
        {
            return context.ScheduleRevision <= 0
                && !context.ScheduleCancellationToken.IsCancellationRequested
                && (context.ScheduleWindowEndUtc is null || clock.GetUtcNow().ToUniversalTime() < context.ScheduleWindowEndUtc);
        }

        return await GetActiveSlotAsync(environment, context, cancellationToken).ConfigureAwait(false) is not null;
    }

    public async Task<int?> GetActiveSlotAsync(
        BrokerEnvironmentKind environment,
        MarketCategoryInstrumentRequestBudgetContext context,
        CancellationToken cancellationToken)
    {
        if (context.ScheduleRevision <= 0 || context.ScheduleCancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var applied = await appliedEnvironmentResolver.ResolveAppliedAsync(cancellationToken).ConfigureAwait(false);
        if (applied is null
            || !applied.IsExecutable
            || !applied.CanAccessMarketData
            || !string.Equals(applied.Provider, "IG", StringComparison.OrdinalIgnoreCase)
            || !Enum.TryParse<BrokerEnvironmentKind>(applied.Kind, true, out var appliedKind)
            || appliedKind != environment
            || ((context.RequestClaim?.BrokerEnvironmentId ?? context.BrokerEnvironmentId) is { } expectedId
                && applied.BrokerEnvironmentId != expectedId)
            || (context.InitialCatalogueClaim is { } initialClaim && applied.BrokerEnvironmentId != initialClaim.BrokerEnvironmentId))
        {
            return null;
        }

        if (context.AppliedEndpointProfile is { } expectedProfile
            && !string.Equals(applied.EndpointProfile, expectedProfile, StringComparison.Ordinal))
        {
            return null;
        }

        PlatformConfigurationSnapshot configuration;
        MarketCategoryInstrumentFrequency frequency;
        try
        {
            configuration = await configurationService.GetRuntimeAsync(null, environment, cancellationToken).ConfigureAwait(false);
            frequency = await frequencyReader.ReadAsync(environment, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (MarketCategoryInstrumentSchedulePolicy.GetScheduleRevision(configuration.TradingSchedule) != context.ScheduleRevision
            || frequency.ForTradingDay(context.TradingDay) != context.EffectiveUpdatesPerDay
            || schedulePolicy.GetWindowEndUtc(configuration.TradingSchedule, context.TradingDay) != context.ScheduleWindowEndUtc
            || clock.GetUtcNow().ToUniversalTime() >= context.ScheduleWindowEndUtc)
        {
            return null;
        }

        if (context.InitialCatalogueClaim is { } claim)
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            if (now >= claim.ExpiresAtUtc || now >= context.CallDeadlineUtc)
            {
                return null;
            }
        }

        var decision = schedulePolicy.Evaluate(new(
            true,
            true,
            environment,
            configuration.TradingSchedule,
            frequency,
            null));
        return decision.IsDue
            && decision.TradingDay == context.TradingDay
            && (context.RequestClaim is not null || context.InitialCatalogueClaim is not null || decision.SlotIndex == context.ScheduledSlot)
            && decision.EffectiveUpdatesPerDay == context.EffectiveUpdatesPerDay
            ? decision.SlotIndex : null;
    }
}
