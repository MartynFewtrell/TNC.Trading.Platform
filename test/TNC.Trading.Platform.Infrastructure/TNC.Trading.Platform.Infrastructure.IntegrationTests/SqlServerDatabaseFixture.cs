using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotNet.Testcontainers.Builders;
using Testcontainers.MsSql;
using TNC.Trading.Platform.Infrastructure.Persistence.EntityFramework;

namespace TNC.Trading.Platform.Infrastructure.IntegrationTests;

public sealed class SqlServerDatabaseFixture : IAsyncLifetime
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(45);

    static SqlServerDatabaseFixture()
    {
        AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseManagedNetworking", true);
        AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseManagedNetworkingOnWindows", true);
    }

    private readonly MsSqlContainer sqlServer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .WithPassword("TncTradingPlatform!Integration1")
        .WithWaitStrategy(
            Wait.ForUnixContainer()
                .UntilMessageIsLogged("Password policy update was successful")
                .UntilMessageIsLogged("SQL Server is now ready for client connections"))
        .Build();
    private string databaseName = string.Empty;
    private string masterConnectionString = string.Empty;
    private string databaseConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        using var timeoutCancellationTokenSource = new CancellationTokenSource(OperationTimeout);
        var cancellationToken = timeoutCancellationTokenSource.Token;

        try
        {
            await sqlServer.StartAsync(cancellationToken).ConfigureAwait(false);
            var connectionBuilder = new SqlConnectionStringBuilder(sqlServer.GetConnectionString());
            databaseName = $"TncTradingPlatformIntegration_{Guid.NewGuid():N}";
            connectionBuilder.InitialCatalog = databaseName;
            databaseConnectionString = connectionBuilder.ConnectionString;
            connectionBuilder.InitialCatalog = "master";
            masterConnectionString = connectionBuilder.ConnectionString;

            await using var connection = new SqlConnection(masterConnectionString);
            await OpenConnectionWithRetryAsync(connection, cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{databaseName}]";
            command.CommandTimeout = (int)OperationTimeout.TotalSeconds;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var logs = await sqlServer.GetLogsAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"Owned SQL Server fixture failed to initialize.\nSTDOUT:\n{logs.Stdout}\nSTDERR:\n{logs.Stderr}", exception);
        }
    }

    private static async Task OpenConnectionWithRetryAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (SqlException) when (attempt < 10)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
            }
        }

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
    }

    internal PlatformDbContext CreateDbContext(params IInterceptor[] interceptors)
    {
        var optionsBuilder = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseSqlServer(databaseConnectionString, sqlOptions => sqlOptions.CommandTimeout((int)OperationTimeout.TotalSeconds));
        if (interceptors.Length > 0)
        {
            optionsBuilder.AddInterceptors(interceptors);
        }

        return new PlatformDbContext(optionsBuilder.Options);
    }

    internal string ConnectionString => databaseConnectionString;
    internal CancellationToken CancellationToken => CancellationToken.None;

    internal static Task<Guid> GetIgDemoBrokerEnvironmentIdAsync(PlatformDbContext context, CancellationToken cancellationToken) =>
        context.BrokerEnvironments
            .Where(item => item.Name == "IG Demo")
            .Select(item => item.BrokerEnvironmentId)
            .SingleAsync(cancellationToken);

    internal async Task ResetDatabaseAsync()
    {
        using var timeoutCancellationTokenSource = new CancellationTokenSource(OperationTimeout);
        var cancellationToken = timeoutCancellationTokenSource.Token;
        await using var connection = new SqlConnection(databaseConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE IF EXISTS [__EFMigrationsHistory];
            DROP TABLE IF EXISTS [AuthRetryCycles];
            DROP TABLE IF EXISTS [AuthRuntimeStates];
            DROP TABLE IF EXISTS [AccountDetailsAccounts];
            DROP TABLE IF EXISTS [AccountDetailsRetrievals];
            DROP TABLE IF EXISTS [ConfigurationAudits];
            DROP TABLE IF EXISTS [DataProtectionKeys];
            DROP TABLE IF EXISTS [IgLoginSnapshots];
            DROP TABLE IF EXISTS [IgProofData];
            DROP TABLE IF EXISTS [NotificationRecords];
            DROP TABLE IF EXISTS [TrailingStopsPreferenceObservations];
            DROP TABLE IF EXISTS [AccountPreferencesDesiredStateAudits];
            DROP TABLE IF EXISTS [AccountPreferencesCurrentStates];
            DROP TABLE IF EXISTS [AccountPreferencesOperations];
            DROP TABLE IF EXISTS [MarketCategoryInstrumentObservations];
            DROP TABLE IF EXISTS [MarketCategoryInstruments];
            DROP TABLE IF EXISTS [MarketCategoryInstrumentCollectionRuns];
            DROP TABLE IF EXISTS [MarketCategoryInstrumentCollectionRequests];
            DROP TABLE IF EXISTS [MarketCategoryInstrumentCatalogStates];
            DROP TABLE IF EXISTS [MarketCategoryInterests];
            DROP TABLE IF EXISTS [MarketCategoryInterestStates];
            DROP TABLE IF EXISTS [InitialMarketCatalogueRequests];
            DROP TABLE IF EXISTS [InstrumentCollectionCategoryAttempts];
            DROP TABLE IF EXISTS [InstrumentCollectionCycleStates];
            DROP TABLE IF EXISTS [InstrumentCollectionSettings];
            DROP TABLE IF EXISTS [MarketCategories];
            DROP TABLE IF EXISTS [MarketCategoryCatalogStates];
            DROP TABLE IF EXISTS [OperationalEvents];
            DROP TABLE IF EXISTS [PlatformConfigurations];
            DROP TABLE IF EXISTS [ProtectedCredentials];
            DROP TABLE IF EXISTS [BrokerEnvironmentRetirementAudits];
            DROP TABLE IF EXISTS [BrokerEnvironmentRetirementTokens];
            DROP TABLE IF EXISTS [BrokerEnvironmentNotificationProfiles];
            DROP TABLE IF EXISTS [BrokerEnvironmentRetryProfiles];
            DROP TABLE IF EXISTS [BrokerEnvironmentScheduleProfiles];
            DROP TABLE IF EXISTS [BrokerEnvironmentSelections];
            DROP TABLE IF EXISTS [BrokerEnvironmentDefaults];
            DROP TABLE IF EXISTS [BrokerEnvironments];
            """;
        command.CommandTimeout = (int)OperationTimeout.TotalSeconds;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(masterConnectionString))
            {
                await using var connection = new SqlConnection(masterConnectionString);
                await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]";
                command.CommandTimeout = (int)OperationTimeout.TotalSeconds;
                await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            await sqlServer.DisposeAsync().ConfigureAwait(false);
        }
    }
}

[CollectionDefinition("SQL Server", DisableParallelization = true)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerDatabaseFixture>
{
}