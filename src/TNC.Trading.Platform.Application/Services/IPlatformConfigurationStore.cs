using TNC.Trading.Platform.Application.Configuration;

namespace TNC.Trading.Platform.Application.Services;

internal interface IPlatformConfigurationStore
{
    Task<PlatformConfigurationSnapshot> ApplyStartupConfigurationAsync(CancellationToken cancellationToken);

    Task<PlatformConfigurationSnapshot> GetCurrentAsync(CancellationToken cancellationToken);

    Task<TradingScheduleConfiguration> ReadTradingScheduleAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("A read-only trading schedule is not available.");

    Task<PlatformConfigurationSnapshot> GetRuntimeAsync(
        PlatformEnvironmentKind? platformEnvironment,
        BrokerEnvironmentKind? brokerEnvironment,
        CancellationToken cancellationToken);

}
