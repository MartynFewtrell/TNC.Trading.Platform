using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;

namespace TNC.Trading.Platform.TestShared.Authentication;

/// <summary>
/// Owns one randomized, closed-box AppHost instance for a test collection.
/// </summary>
public sealed class ManagedAppHostFixture : IAsyncLifetime
{
    static ManagedAppHostFixture()
    {
        AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseManagedNetworking", true);
        AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseManagedNetworkingOnWindows", true);
    }

    // Bounds a cold start of fresh SQL Server and Keycloak containers while other AppHost test projects start concurrently.
    private static readonly TimeSpan InitializationTimeout = TimeSpan.FromMinutes(5);
    private readonly IReadOnlyDictionary<string, string?> configuration;
    private IDistributedApplicationTestingBuilder? builder;
    private DistributedApplication? application;

    public ManagedAppHostFixture(IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var fixtureConfiguration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AppHost:UsePersistentKeycloakState"] = bool.FalseString,
            ["AppHost:UsePersistentSqlState"] = bool.FalseString,
            ["AppHost:UseStableKeycloakPort"] = bool.FalseString
        };

        if (configuration is not null)
        {
            foreach (var setting in configuration)
            {
                fixtureConfiguration[setting.Key] = setting.Value;
            }
        }

        this.configuration = fixtureConfiguration;
    }

    public Uri WebEndpointUri { get; private set; } = null!;

    public Uri ApiEndpointUri { get; private set; } = null!;

    public Uri KeycloakEndpointUri { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        ConfigureRepositoryLocalDotnet();
        using var timeout = new CancellationTokenSource(InitializationTimeout);
        var token = timeout.Token;

        try
        {
            using (await AppHostStartupLock.AcquireAsync(Projects.TNC_Trading_Platform_AppHost.ProjectPath, token).ConfigureAwait(false))
            {
                builder = await DistributedApplicationTestingBuilder
                    .CreateAsync<Projects.TNC_Trading_Platform_AppHost>(
                        configuration
                            .Where(setting => setting.Value is not null)
                            .Select(setting => $"--{setting.Key}={setting.Value}")
                            .ToArray(),
                        cancellationToken: token)
                    .ConfigureAwait(false);
                application = await builder.BuildAsync(token).ConfigureAwait(false);
                await application.StartAsync(token).ConfigureAwait(false);

                // StartAsync can return while Aspire's coordinated project build is still running; the project
                // resources only leave their pre-launch states after that build completes.
                await Task.WhenAll(
                    WaitForResourceLaunchedAsync("api", token),
                    WaitForResourceLaunchedAsync("web", token)).ConfigureAwait(false);
            }

            await WaitForResourceHealthyAsync("keycloak", token).ConfigureAwait(false);
            await WaitForResourceHealthyAsync("api", token).ConfigureAwait(false);
            await WaitForResourceHealthyAsync("web", token).ConfigureAwait(false);
            WebEndpointUri = application.GetEndpoint("web", "https");
            ApiEndpointUri = application.GetEndpoint("api", "https");
            KeycloakEndpointUri = application.GetEndpoint("keycloak", "http");
            using var apiReadinessClient = CreateApiClient();
            await WaitForApiReadinessAsync(apiReadinessClient, token).ConfigureAwait(false);
        }
        catch (Exception startupException)
        {
            if (application is not null)
            {
                startupException.Data["AspireResourceStates"] = GetResourceStateDiagnostics(application);
                startupException.Data["AspireApiLogs"] = await GetResourceLogDiagnosticsAsync(application, "api").ConfigureAwait(false);
                startupException.Data["AspireKeycloakLogs"] = await GetResourceLogDiagnosticsAsync(application, "keycloak").ConfigureAwait(false);
            }

            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Managed AppHost fixture failed to start; see AspireResourceStates and AspireApiLogs for resource diagnostics.", startupException);
        }
    }

    public HttpClient CreateApiClient() => CreateHttpClient("api", "https");

    public HttpClient CreateWebClient() => CreateHttpClient("web", "https");

    public async Task<SqlConnection> OpenDisposableDatabaseAsync(CancellationToken cancellationToken)
    {
        var host = application ?? throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        var connectionString = await host.GetConnectionStringAsync("platformdb", cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The managed AppHost fixture did not expose the platformdb connection string.");
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task ResetAccountPreferencesAsync(string sessionAccountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionAccountId);
        if (application is null)
        {
            throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        }

        var connectionString = await application.GetConnectionStringAsync("platformdb", cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The managed AppHost fixture did not expose the platformdb connection string.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @demoBrokerEnvironmentId UNIQUEIDENTIFIER;
            SELECT @demoBrokerEnvironmentId = [BrokerEnvironmentId] FROM [BrokerEnvironments] WHERE [NormalizedName] = 'IG DEMO';
            UPDATE [IgLoginSnapshots]
            SET [CurrentAccountId] = @sessionAccountId,
                [CapturedAtUtc] = DATEADD(second, 1, SYSUTCDATETIME())
            WHERE [BrokerEnvironment] = 'Demo';
            IF @@ROWCOUNT = 0
            BEGIN
                INSERT INTO [IgLoginSnapshots]
                ([IgLoginSnapshotId], [BrokerEnvironmentId], [BrokerEnvironment], [CapturedAtUtc], [TradingDay], [SnapshotKind], [CurrentAccountId], [ResponseHeadersJson], [RawNonSecretPayloadJson])
                VALUES (NEWID(), @demoBrokerEnvironmentId, 'Demo', SYSUTCDATETIME(), CONVERT(date, SYSUTCDATETIME()), 'Latest', @sessionAccountId, '{}', '{}');
            END;
            DELETE FROM [TrailingStopsPreferenceObservations]
            WHERE [BrokerEnvironmentId] = @demoBrokerEnvironmentId;
            DELETE audit
            FROM [AccountPreferencesDesiredStateAudits] AS audit
            INNER JOIN [AccountPreferencesCurrentStates] AS state
                ON state.[AccountPreferencesCurrentStateId] = audit.[AccountPreferencesCurrentStateId]
            WHERE state.[BrokerEnvironmentId] = @demoBrokerEnvironmentId;
            DELETE FROM [AccountPreferencesOperations]
            WHERE [BrokerEnvironmentId] = @demoBrokerEnvironmentId;
            UPDATE [AccountPreferencesCurrentStates]
            SET [AccountId] = @sessionAccountId,
                [DesiredTrailingStopsEnabled] = 0,
                [DesiredRevision] = 1,
                [DesiredActor] = 'test-fixture',
                [DesiredChangedAtUtc] = SYSUTCDATETIME(),
                [ObservedTrailingStopsEnabled] = 0,
                [ObservedAccountId] = @sessionAccountId,
                [ObservedAtUtc] = SYSUTCDATETIME(),
                [AuthenticationSnapshotId] = NULL,
                [AttemptId] = NULL,
                [VerificationStatus] = 'InSync',
                [LastVerifiedAtUtc] = SYSUTCDATETIME(),
                [NextRetryAtUtc] = NULL,
                [RetryCount] = 0,
                [FailureSummary] = NULL,
                [CorrelationId] = NULL
            WHERE [BrokerEnvironmentId] = @demoBrokerEnvironmentId;
            IF @@ROWCOUNT = 0
            BEGIN
                INSERT INTO [AccountPreferencesCurrentStates]
                ([AccountPreferencesCurrentStateId], [PlatformEnvironment], [BrokerEnvironment], [BrokerEnvironmentId], [AccountId], [DesiredTrailingStopsEnabled], [DesiredRevision], [DesiredActor], [DesiredChangedAtUtc], [ObservedTrailingStopsEnabled], [ObservedAccountId], [ObservedAtUtc], [VerificationStatus], [LastVerifiedAtUtc], [RetryCount])
                VALUES (NEWID(), 'Desktop', 'Demo', @demoBrokerEnvironmentId, @sessionAccountId, 0, 1, 'test-fixture', SYSUTCDATETIME(), 0, @sessionAccountId, SYSUTCDATETIME(), 'InSync', SYSUTCDATETIME(), 0);
            END;
            """;
        command.Parameters.AddWithValue("@sessionAccountId", sessionAccountId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAccountPreferencesSessionAccountAsync(string sessionAccountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionAccountId);
        if (application is null)
        {
            throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        }

        var connectionString = await application.GetConnectionStringAsync("platformdb", cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The managed AppHost fixture did not expose the platformdb connection string.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE [IgLoginSnapshots]
                        SET [CurrentAccountId] = @sessionAccountId,
                                [CapturedAtUtc] = DATEADD(second, 1, SYSUTCDATETIME())
                        WHERE [BrokerEnvironment] = 'Demo'
                            AND [SnapshotKind] = 'Latest';
            """;
        command.Parameters.AddWithValue("@sessionAccountId", sessionAccountId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAccountPreferencesTargetAccountAsync(string targetAccountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetAccountId);
        if (application is null)
        {
            throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        }

        var connectionString = await application.GetConnectionStringAsync("platformdb", cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The managed AppHost fixture did not expose the platformdb connection string.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE [AccountPreferencesCurrentStates]
            SET [AccountId] = @targetAccountId,
                [ObservedAccountId] = @targetAccountId
            WHERE [PlatformEnvironment] = 'Desktop' AND [BrokerEnvironment] = 'Demo';
            """;
        command.Parameters.AddWithValue("@targetAccountId", targetAccountId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAccountPreferencesAccountSwitchAsync(string sessionAccountId, string targetAccountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionAccountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetAccountId);
        if (application is null)
        {
            throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        }

        var connectionString = await application.GetConnectionStringAsync("platformdb", cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The managed AppHost fixture did not expose the platformdb connection string.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE [IgLoginSnapshots]
            SET [CurrentAccountId] = @sessionAccountId,
                [CapturedAtUtc] = DATEADD(second, 1, SYSUTCDATETIME())
            WHERE [BrokerEnvironment] = 'Demo' AND [SnapshotKind] = 'Latest';
            UPDATE [AccountPreferencesCurrentStates]
            SET [AccountId] = @targetAccountId,
                [ObservedAccountId] = @targetAccountId
            WHERE [PlatformEnvironment] = 'Desktop' AND [BrokerEnvironment] = 'Demo';
            """;
        command.Parameters.AddWithValue("@sessionAccountId", sessionAccountId);
        command.Parameters.AddWithValue("@targetAccountId", targetAccountId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task WaitForResourceHealthyAsync(string resourceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        return application?.ResourceNotifications.WaitForResourceHealthyAsync(resourceName, cancellationToken)
            ?? throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
    }

    public async Task DisposeAsync()
    {
        var currentApplication = application;
        var currentBuilder = builder;

        if (currentApplication is null && currentBuilder is null)
        {
            return;
        }

        await AppHostCleanup.DisposeAsync(
            async () =>
            {
                if (currentApplication is not null)
                {
                    await currentApplication.StopAsync().ConfigureAwait(false);
                }
            },
            async () =>
            {
                try
                {
                    if (currentApplication is not null)
                    {
                        await currentApplication.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    application = null;
                }
            },
            async () =>
            {
                try
                {
                    if (currentBuilder is not null)
                    {
                        await currentBuilder.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    builder = null;
                }
            }).ConfigureAwait(false);
    }

    private Task WaitForResourceLaunchedAsync(string resourceName, CancellationToken cancellationToken) =>
        application?.ResourceNotifications.WaitForResourceAsync(
            resourceName,
            [KnownResourceStates.Running, KnownResourceStates.FailedToStart, KnownResourceStates.Exited, KnownResourceStates.Finished],
            cancellationToken)
        ?? throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");

    private static void ConfigureRepositoryLocalDotnet()
    {
        var repositoryRoot = FindRepositoryRoot();
        if (repositoryRoot is null)
        {
            return;
        }

        var dotnetDirectory = Path.Combine(repositoryRoot, "dotnet");
        var dotnetHost = Path.Combine(dotnetDirectory, "dotnet.exe");
        if (!File.Exists(dotnetHost))
        {
            return;
        }

        Environment.SetEnvironmentVariable("DOTNET_ROOT", dotnetDirectory);
        Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", dotnetHost);
        Environment.SetEnvironmentVariable("DOTNET_MULTILEVEL_LOOKUP", "0");
        var existingPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", dotnetDirectory + ";" + (existingPath ?? string.Empty));
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string GetResourceStateDiagnostics(DistributedApplication application)
    {
        var names = new[] { "sql", "platformdb", "mailpit", "keycloak", "api", "web" };
        var diagnostics = names
            .Select(name => application.ResourceNotifications.TryGetCurrentState(name, out var resourceEvent)
                ? $"{name}={resourceEvent.Snapshot.State?.Text ?? "Unknown"}"
                : $"{name}=Unavailable")
            .ToArray();
        return string.Join(", ", diagnostics);
    }

    private static async Task<string> GetResourceLogDiagnosticsAsync(DistributedApplication application, string resourceName)
    {
        var logger = application.Services.GetRequiredService<ResourceLoggerService>();
        var lines = new List<string>();
        await foreach (var batch in logger.GetAllAsync(resourceName).ConfigureAwait(false))
        {
            foreach (var logLine in batch)
            {
                lines.Add(logLine.Content);
                if (lines.Count == 40)
                {
                    break;
                }
            }

            if (lines.Count == 40)
            {
                break;
            }
        }

        return lines.Count == 0 ? "No logs available." : string.Join(Environment.NewLine, lines);
    }

    private HttpClient CreateHttpClient(string resourceName, string? endpointName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        if (application is null)
        {
            throw new InvalidOperationException("The managed AppHost fixture has not been initialized.");
        }

        return endpointName is null
            ? application.CreateHttpClient(resourceName)
            : application.CreateHttpClient(resourceName, endpointName);
    }

    private static async Task WaitForApiReadinessAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        HttpStatusCode? lastStatusCode = null;
        Exception? lastError = null;
        try
        {
            while (true)
            {
                try
                {
                    using var readinessResponse = await httpClient.GetAsync("/health/ready", cancellationToken).ConfigureAwait(false);
                    lastStatusCode = readinessResponse.StatusCode;
                    lastError = null;
                    if (lastStatusCode == HttpStatusCode.OK)
                    {
                        return;
                    }
                }
                catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastError = exception;
                }
                catch (IOException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastError = exception;
                }
                catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastError = exception;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The AppHost API did not become ready within the initialization timeout. Last HTTP status: {lastStatusCode?.ToString() ?? "none"}.",
                lastError);
        }
    }
}