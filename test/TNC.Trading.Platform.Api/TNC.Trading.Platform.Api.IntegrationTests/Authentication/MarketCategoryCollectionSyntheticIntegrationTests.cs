using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace TNC.Trading.Platform.Api.IntegrationTests.Authentication;

[Collection(AuthenticationIntegrationTestCollection.Name)]
public sealed class MarketCategoryCollectionSyntheticIntegrationTests(SyntheticTokenIntegrationTestFixture fixture)
{
    private const string ListPath = "/api/platform/market-categories";

    /// <summary>
    /// Plan steps 3.1.1 and 3.1.3: exercise hosted authentication, JSON binding and admission
    /// against a fresh applied environment. Zero allowance and no credentials keep this provider-free.
    /// </summary>
    [Fact]
    public async Task RequestInitialCatalogue_ShouldEnforceRoleBindingAndSetup_WhenEnvironmentHasNoSnapshot()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var client = fixture.CreateApiClient();
        await using var db = await fixture.OpenDisposableDatabaseAsync(token);
        using var readApplied = db.CreateCommand();
        readApplied.CommandText = "SELECT AppliedBrokerEnvironmentId FROM BrokerEnvironmentSelections WHERE SelectionId = 1;";
        var original = await readApplied.ExecuteScalarAsync(token);
        var environmentId = Guid.NewGuid();
        const string Apply = "UPDATE BrokerEnvironmentSelections SET AppliedBrokerEnvironmentId = @id WHERE SelectionId = 1;";

        try
        {
            using var seed = db.CreateCommand();
            seed.CommandText = """
                INSERT INTO BrokerEnvironments
                    (BrokerEnvironmentId, Name, NormalizedName, Provider, Kind, Lifecycle, Availability, EndpointProfile, CreatedAtUtc, UpdatedAtUtc)
                VALUES (@id, CONVERT(nvarchar(36), @id), CONVERT(nvarchar(36), @id), 'IG', 'Demo', 'Active', 'Available', 'IgDemo', SYSUTCDATETIME(), SYSUTCDATETIME());
                INSERT INTO InstrumentCollectionSettings
                    (BrokerEnvironmentId, CurrentUpdatesPerDay, ApprovedNonTradingDailyRequestAllowance) VALUES (@id, 1, 0);
                """ + "\n" + Apply;
            seed.Parameters.AddWithValue("@id", environmentId);
            await seed.ExecuteNonQueryAsync(token);

            using var forbidden = await PostAsync("Viewer", "platform.viewer", retry: false);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

            using var valid = await PostAsync("Operator", "platform.operator", retry: false);
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            using var admission = JsonDocument.Parse(await valid.Content.ReadAsStringAsync(token));
            Assert.Equal("SetupRequired", admission.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(JsonValueKind.Null, admission.RootElement.GetProperty("status").ValueKind);

            using var invalid = await PostAsync("Operator", "platform.operator", retry: true);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(token));
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("FailedRequestId", out _));

            using var readRequests = db.CreateCommand();
            readRequests.CommandText = "SELECT COUNT(*) FROM InitialMarketCatalogueRequests WHERE BrokerEnvironmentId = @id;";
            readRequests.Parameters.AddWithValue("@id", environmentId);
            Assert.Equal(0, (int)(await readRequests.ExecuteScalarAsync(token))!);
        }
        finally
        {
            using var restore = db.CreateCommand();
            restore.CommandText = Apply;
            restore.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = original ?? DBNull.Value;
            await restore.ExecuteNonQueryAsync(CancellationToken.None);
        }

        async Task<HttpResponseMessage> PostAsync(string role, string scope, bool retry)
        {
            using var request = TestJwtTokenFactory.CreateAuthenticatedRequest(HttpMethod.Post, $"{ListPath}/initial-catalogue",
                $"fixture-{role}", [role], [scope]);
            request.Content = JsonContent.Create(new { expectedEnvironmentId = environmentId, retry });
            return await client.SendAsync(request, token);
        }
    }

    [Fact]
    public async Task SavedReadsAndOperatorCommands_RespectRolesContextAndZeroAllowance()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var client = fixture.CreateApiClient();
        await using var db = await fixture.OpenDisposableDatabaseAsync(token);
        var original = await ScalarAsync("SELECT AppliedBrokerEnvironmentId FROM BrokerEnvironmentSelections WHERE SelectionId = 1;");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        foreach (var id in new[] { first, second })
        {
            await ExecuteAsync("""
                INSERT INTO BrokerEnvironments
                    (BrokerEnvironmentId, Name, NormalizedName, Provider, Kind, Lifecycle, Availability, EndpointProfile, CreatedAtUtc, UpdatedAtUtc)
                VALUES (@id, CONVERT(nvarchar(36), @id), CONVERT(nvarchar(36), @id), 'IG', 'Demo', 'Active', 'Available', 'IgDemo', SYSUTCDATETIME(), SYSUTCDATETIME());
                INSERT INTO InstrumentCollectionSettings
                    (BrokerEnvironmentId, CurrentUpdatesPerDay, ApprovedNonTradingDailyRequestAllowance) VALUES (@id, 1, 0);
                INSERT INTO MarketCategoryCatalogStates (BrokerEnvironmentId, LastRefreshedAtUtc, Revision)
                    VALUES (@id, SYSUTCDATETIME(), 1);
                INSERT INTO MarketCategoryInterestStates (BrokerEnvironmentId, Revision) VALUES (@id, 7);
                INSERT INTO MarketCategories (BrokerEnvironmentId, Code, NonTradeable)
                    SELECT @id, code, 0 FROM (VALUES ('PREVIEW'), ('ADMINPREVIEW'), ('FAILEDOP'), ('FAILEDADMIN'),
                        ('WAIT'), ('EMPTY'), ('EMPTYACTIVE'), ('TOOSMALL')) AS c(code);
                INSERT INTO MarketCategoryInstrumentCollectionRequests
                    (BrokerEnvironmentId, CategoryCode, Source, RequestedAtUtc, State, EligibleAtUtc, SafeReason,
                     LeaseFence, AttemptCount, TransientFailureCount)
                    VALUES (@id, 'FAILEDOP', 'Preview', DATEADD(minute, -2, SYSUTCDATETIME()), 'Failed', DATEADD(minute, -1, SYSUTCDATETIME()), 'Timeout', 1, 1, 1),
                           (@id, 'FAILEDADMIN', 'Preview', DATEADD(minute, -2, SYSUTCDATETIME()), 'Failed', DATEADD(minute, -1, SYSUTCDATETIME()), 'Unavailable', 1, 1, 1),
                           (@id, 'WAIT', 'Preview', SYSUTCDATETIME(), 'WaitingForAllowance', DATEADD(day, 1, SYSUTCDATETIME()), 'AllowanceZero', 0, 0, 0),
                           (@id, 'EMPTYACTIVE', 'Interest', SYSUTCDATETIME(), 'WaitingForWindow', DATEADD(day, 1, SYSUTCDATETIME()), 'WindowClosed', 0, 0, 0),
                           (@id, 'TOOSMALL', 'Preview', SYSUTCDATETIME(), 'Failed', SYSUTCDATETIME(), 'AllowanceTooSmall', 1, 1, 0),
                           (@id, 'EMPTY', 'Preview', DATEADD(minute, -2, SYSUTCDATETIME()), 'Failed', DATEADD(minute, -1, SYSUTCDATETIME()), 'Timeout', 1, 1, 1);
                INSERT INTO MarketCategoryInstrumentCatalogStates
                    (BrokerEnvironmentId, CategoryCode, SnapshotVersion, CollectionId, LastRefreshedAtUtc)
                    VALUES (@id, 'EMPTY', 1, NEWID(), SYSUTCDATETIME()),
                           (@id, 'EMPTYACTIVE', 1, NEWID(), SYSUTCDATETIME());
                """, id);
        }

        const string Apply = "UPDATE BrokerEnvironmentSelections SET AppliedBrokerEnvironmentId = @id WHERE SelectionId = 1;";
        try
        {
            await ExecuteAsync(Apply, first);
            var list = await SendAsync(HttpMethod.Get, ListPath, "Viewer", HttpStatusCode.OK);
            Assert.Equal(first, list.GetProperty("appliedEnvironmentId").GetGuid());
            Assert.Equal(7, list.GetProperty("interestRevision").GetInt64());
            var waiting = Assert.Single(list.GetProperty("categories").EnumerateArray(), row => row.GetProperty("code").GetString() == "WAIT");
            AssertWaiting(waiting.GetProperty("request"));
            var waitingPage = await GetPageAsync("WAIT");
            Assert.Equal("NeverCollected", waitingPage.GetProperty("state").GetString());
            AssertWaiting(waitingPage.GetProperty("request"));
            var previewPage = await GetPageAsync("PREVIEW");
            Assert.Equal(JsonValueKind.Null, previewPage.GetProperty("request").ValueKind);
            var empty = await GetPageAsync("EMPTY");
            Assert.Equal("Complete", empty.GetProperty("state").GetString());
            Assert.Equal(0, empty.GetProperty("instruments").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, empty.GetProperty("request").ValueKind);
            var activeWithSnapshot = await GetPageAsync("EMPTYACTIVE");
            Assert.Equal("Complete", activeWithSnapshot.GetProperty("state").GetString());
            Assert.Equal("WaitingForWindow", activeWithSnapshot.GetProperty("request").GetProperty("state").GetString());
            var tooSmall = (await GetPageAsync("TOOSMALL")).GetProperty("request");
            Assert.Equal("AllowanceTooSmall", tooSmall.GetProperty("safeReason").GetString());
            Assert.False(tooSmall.GetProperty("retryEligible").GetBoolean());
            Assert.Equal(6, await CountRequestsAsync(first));

            var failed = (await GetPageAsync("FAILEDOP")).GetProperty("request");
            Assert.Equal("Failed", failed.GetProperty("state").GetString());
            Assert.Equal("Timeout", failed.GetProperty("safeReason").GetString());
            Assert.True(failed.GetProperty("retryEligible").GetBoolean());
            var failedId = failed.GetProperty("retryRequestId").GetInt64();
            await PostAsync("PREVIEW", "Viewer", HttpStatusCode.Forbidden, first);
            await PostAsync("FAILEDOP", "Viewer", HttpStatusCode.Forbidden, first, failedId);
            await PostAsync("MISSING", "Operator", HttpStatusCode.NotFound, first);
            await PostAsync("PREVIEW", "Operator", HttpStatusCode.BadRequest, first, intent: "Retry");
            await PostAsync("PREVIEW", "Operator", HttpStatusCode.Conflict, first, failedId);
            await PostAsync("EMPTY", "Operator", HttpStatusCode.OK, first);
            var retained = await PostAsync("FAILEDOP", "Operator", HttpStatusCode.OK, first);
            Assert.Equal(failedId, retained.GetProperty("request").GetProperty("retryRequestId").GetInt64());
            Assert.Equal(6, await CountRequestsAsync(first));

            var preview = await PostAsync("PREVIEW", "Operator", HttpStatusCode.OK, first);
            Assert.Equal(first, preview.GetProperty("appliedEnvironmentId").GetGuid());
            Assert.Equal("NeverCollected", preview.GetProperty("state").GetString());
            Assert.False(preview.GetProperty("interested").GetBoolean());
            await PostAsync("PREVIEW", "Operator", HttpStatusCode.OK, first);
            await PostAsync("ADMINPREVIEW", "Administrator", HttpStatusCode.OK, first);
            await PostAsync("FAILEDOP", "Operator", HttpStatusCode.OK, first, failedId);
            await PostAsync("FAILEDOP", "Operator", HttpStatusCode.OK, first, failedId);
            var adminFailedId = (await GetPageAsync("FAILEDADMIN")).GetProperty("request").GetProperty("retryRequestId").GetInt64();
            await PostAsync("FAILEDADMIN", "Administrator", HttpStatusCode.OK, first, adminFailedId);
            Assert.Equal(10, await CountRequestsAsync(first));
            Assert.Equal(7L, (long)(await ScalarAsync(RevisionQuery, first))!);
            Assert.Equal(0, (int)(await ScalarAsync(InterestCountQuery, first))!);

            await ExecuteAsync(Apply, second);
            var switched = await SendAsync(HttpMethod.Get, ListPath, "Viewer", HttpStatusCode.OK);
            Assert.Equal(second, switched.GetProperty("appliedEnvironmentId").GetGuid());
            Assert.Equal(7, switched.GetProperty("interestRevision").GetInt64());
            Assert.Equal(JsonValueKind.Null, (await GetPageAsync("PREVIEW")).GetProperty("request").ValueKind);
            var targetFailedId = (await GetPageAsync("FAILEDOP")).GetProperty("request").GetProperty("retryRequestId").GetInt64();
            await PostAsync("PREVIEW", "Operator", HttpStatusCode.Conflict, first);
            await PostAsync("FAILEDOP", "Operator", HttpStatusCode.Conflict, first, targetFailedId);
            var interestPath = $"{ListPath}/PREVIEW/interest";
            await SendAsync(HttpMethod.Put, interestPath, "Operator", HttpStatusCode.Conflict,
                new { interested = true, expectedRevision = 7, expectedEnvironmentId = first });
            await SendAsync(HttpMethod.Put, interestPath, "Operator", HttpStatusCode.Conflict,
                new { interested = true, expectedRevision = 6 });
            Assert.Equal(6, await CountRequestsAsync(second));
            Assert.Equal(7L, (long)(await ScalarAsync(RevisionQuery, second))!);
            Assert.Equal(0, (int)(await ScalarAsync(InterestCountQuery, second))!);
            Assert.Equal(10, await CountRequestsAsync(first));
            Assert.Equal(7L, (long)(await ScalarAsync(RevisionQuery, first))!);
            Assert.Equal(0, (int)(await ScalarAsync(InterestCountQuery, first))!);

            // Legacy unstamped Interest still addresses the currently applied context.
            await SendAsync(HttpMethod.Put, interestPath, "Operator", HttpStatusCode.OK,
                new { interested = true, expectedRevision = 7 });
            Assert.Equal(7, await CountRequestsAsync(second));
            Assert.Equal(8L, (long)(await ScalarAsync(RevisionQuery, second))!);
            Assert.True((await GetPageAsync("PREVIEW")).GetProperty("interested").GetBoolean());
            foreach (var id in new[] { first, second })
            {
                Assert.Equal(0, (int)(await ScalarAsync("""
                    SELECT ApprovedNonTradingDailyRequestAllowance FROM InstrumentCollectionSettings WHERE BrokerEnvironmentId = @id;
                    """, id))!);
                Assert.Equal(0, (int)(await ScalarAsync("""
                    SELECT COALESCE(SUM(UsedRequestBudget), 0) FROM InstrumentCollectionCycleStates WHERE BrokerEnvironmentId = @id;
                    """, id))!);
                Assert.Equal(0, (int)(await ScalarAsync("""
                    SELECT COUNT(*) FROM MarketCategoryInstrumentCollectionRuns WHERE BrokerEnvironmentId = @id;
                    """, id))!);
                Assert.Equal(0, (int)(await ScalarAsync("""
                    SELECT COUNT(*) FROM ProtectedCredentials WHERE BrokerEnvironmentId = @id;
                    """, id))!);
            }
            await ExecuteAsync("UPDATE BrokerEnvironmentSelections SET AppliedBrokerEnvironmentId = NULL WHERE SelectionId = 1;", second);
            await SendAsync(HttpMethod.Get, $"{ListPath}/PREVIEW/instruments", "Viewer", HttpStatusCode.ServiceUnavailable);
            await PostAsync("PREVIEW", "Operator", HttpStatusCode.ServiceUnavailable, second);
        }
        finally
        {
            using var cleanup = db.CreateCommand();
            cleanup.CommandText = Apply;
            cleanup.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = original ?? DBNull.Value;
            await cleanup.ExecuteNonQueryAsync(CancellationToken.None);
        }

        Task<JsonElement> GetPageAsync(string code) =>
            SendAsync(HttpMethod.Get, $"{ListPath}/{code}/instruments", "Viewer", HttpStatusCode.OK);

        Task<JsonElement> PostAsync(string code, string role, HttpStatusCode status, Guid stamp, long? failure = null, string? intent = null) =>
            SendAsync(HttpMethod.Post, $"{ListPath}/{code}/instruments/collection", role, status,
                new { intent = intent ?? (failure.HasValue ? "Retry" : "Preview"), expectedEnvironmentId = stamp, failedRequestId = failure });

        async Task<JsonElement> SendAsync(HttpMethod method, string path, string role, HttpStatusCode status, object? body = null)
        {
            var scope = role switch { "Operator" => "platform.operator", "Administrator" => "platform.admin", _ => "platform.viewer" };
            using var request = TestJwtTokenFactory.CreateAuthenticatedRequest(method, path, $"fixture-{role}", [role], [scope]);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await client.SendAsync(request, token);
            Assert.Equal(status, response.StatusCode);
            if (status != HttpStatusCode.OK)
            {
                return default;
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return json.RootElement.Clone();
        }

        async Task ExecuteAsync(string sql, Guid id)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@id", id);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task<object?> ScalarAsync(string sql, Guid? id = null)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            if (id.HasValue)
            {
                command.Parameters.AddWithValue("@id", id.Value);
            }

            return await command.ExecuteScalarAsync(token);
        }

        async Task<int> CountRequestsAsync(Guid id) =>
            (int)(await ScalarAsync("SELECT COUNT(*) FROM MarketCategoryInstrumentCollectionRequests WHERE BrokerEnvironmentId = @id;", id))!;
    }

    private const string RevisionQuery = "SELECT Revision FROM MarketCategoryInterestStates WHERE BrokerEnvironmentId = @id;";
    private const string InterestCountQuery = "SELECT COUNT(*) FROM MarketCategoryInterests WHERE BrokerEnvironmentId = @id;";

    private static void AssertWaiting(JsonElement request)
    {
        Assert.Equal("WaitingForAllowance", request.GetProperty("state").GetString());
        Assert.Equal("AllowanceZero", request.GetProperty("safeReason").GetString());
        Assert.True(request.GetProperty("nextEligibleAtUtc").TryGetDateTimeOffset(out _));
        Assert.False(request.GetProperty("retryEligible").GetBoolean());
    }
}
