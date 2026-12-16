using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Saas.Api;
using Xunit;

public sealed class AuditLogApiTests(AuditLogApiFixture app) : IClassFixture<AuditLogApiFixture>
{
    [Fact]
    public async Task FiltersBeforePagingWithExactMatchesAndStableOrdering()
    {
        using var client = await app.Login("Admin");
        var first = await Rows(client, "?correlationId=exact&page=1");
        var second = await Rows(client, "?correlationId=exact&page=2");
        Assert.Equal(50, first.Length);
        Assert.Equal(2, second.Length);
        Assert.All(first.Concat(second), row => Assert.Equal("exact", row.GetProperty("correlationId").GetString()));
        Assert.Equal(first.Concat(second).Select(Id).Order(StringComparer.Ordinal), first.Concat(second).Select(Id));

        var all = await Rows(client, "?page=1");
        Assert.Equal(50, all.Length);
        Assert.Equal("after-latest", Operation(all[0]));
        Assert.Contains(all, row => row.GetProperty("correlationId").GetString() == "other");
        Assert.Empty(await Rows(client, "?correlationId=missing"));
        Assert.Empty(await Rows(client, "?correlationId=exact%25"));
        Assert.Single(await Rows(client, "?correlationId=exact-extra"));
    }

    [Fact]
    public async Task CombinesActorAndJstDateBoundaries()
    {
        using var client = await app.Login("Admin");
        const string prefix = "?correlationId=boundary&actor=boundary-actor";
        var day = await Rows(client, prefix + "&startDate=2026-12-16&endDate=2026-12-16");
        Assert.Equal(new[] { "at-end-before", "at-start" }, day.Select(Operation));
        Assert.Equal(new[] { "at-end", "at-end-before", "at-start" },
            (await Rows(client, prefix + "&startDate=2026-12-16")).Select(Operation));
        Assert.Equal(new[] { "at-end-before", "at-start", "before-start" },
            (await Rows(client, prefix + "&endDate=2026-12-16")).Select(Operation));
        Assert.Single(await Rows(client, "?actor=boundary-actor-extra"));
        Assert.Equal(52, (await Rows(client, "?actor=demo%3ASales&pageSize=100")).Length);
        Assert.Empty(await Rows(client, "?correlationId=exact&actor=boundary-actor"));
        Assert.Empty(await Rows(client, "?actor=DEMO%3ASales"));
    }

    [Fact]
    public async Task HistoricalJstMidnightGapUsesTheFirstInstantOfTheDay()
    {
        using var client = await app.Login("Admin");
        const string prefix = "?actor=historical";
        Assert.Equal(new[] { "after-gap" },
            (await Rows(client, prefix + "&startDate=1948-05-02")).Select(Operation));
        Assert.Equal(new[] { "before-gap" },
            (await Rows(client, prefix + "&endDate=1948-05-01")).Select(Operation));
    }

    [Fact]
    public async Task DateRangeSupportsRepresentableExtremes()
    {
        using var client = await app.Login("Admin");
        Assert.Equal(52, (await Rows(client,
            "?correlationId=exact&startDate=0001-01-01&endDate=9999-12-31&pageSize=100")).Length);
        Assert.Equal(new[] { "earliest" }, (await Rows(client,
            "?actor=extremes&startDate=0001-01-01&endDate=0001-01-01")).Select(Operation));
        Assert.Equal(new[] { "latest-in-day" }, (await Rows(client,
            "?actor=extremes&startDate=9999-12-31&endDate=9999-12-31")).Select(Operation));
    }

    [Theory]
    [InlineData("?startDate=2026-2-01")]
    [InlineData("?startDate=2026-02-30")]
    [InlineData("?startDate=0000-01-01")]
    [InlineData("?endDate=not-a-date")]
    [InlineData("?startDate=2026-12-17&endDate=2026-12-16")]
    public async Task InvalidDatesReturnProblemDetails(string query)
    {
        using var client = await app.Login("Admin");
        using var response = await client.GetAsync("/api/audit-logs" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_request", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(response.Headers.GetValues("X-Correlation-ID").Single(),
            body.RootElement.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("Operations")]
    public async Task OtherRolesCannotReadFilteredLogs(string role)
    {
        using var client = await app.Login(role);
        using var response = await client.GetAsync("/api/audit-logs?correlationId=exact&startDate=2026-12-16");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Object, body.RootElement.ValueKind);
        using var invalid = await client.GetAsync("/api/audit-logs?startDate=invalid");
        Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);
    }

    private static async Task<JsonElement[]> Rows(HttpClient client, string query)
    {
        using var response = await client.GetAsync("/api/audit-logs" + query);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement[]>()
            ?? throw new InvalidOperationException("Audit response was null.");
    }

    private static string? Id(JsonElement row) => row.GetProperty("id").GetString();
    private static string? Operation(JsonElement row) => row.GetProperty("operation").GetString();
}

public sealed class AuditLogApiFixture : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"audit-api-{Guid.NewGuid():N}");
    private Process? process;
    private string? apiUrl;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "app.sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString();
        await new Db(connectionString).Migrate();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO audit_logs(id,actor,operation,entity,entity_id,occurred_at,correlation_id)
                VALUES ($id,$actor,$operation,'Test',$entity,$time,$correlation)
                """;
            foreach (var name in new[] { "$id", "$actor", "$operation", "$entity", "$time", "$correlation" })
                command.Parameters.Add(new SqliteParameter(name, ""));

            async Task Insert(int number, string actor, string operation, string time, string correlation)
            {
                command.Parameters["$id"].Value = new Guid(number, 0, 0, new byte[8]).ToString();
                command.Parameters["$actor"].Value = actor;
                command.Parameters["$operation"].Value = operation;
                command.Parameters["$entity"].Value = Guid.Empty.ToString();
                command.Parameters["$time"].Value = time;
                command.Parameters["$correlation"].Value = correlation;
                await command.ExecuteNonQueryAsync();
            }

            for (var i = 1; i <= 52; i++)
                await Insert(i, "demo:Sales", "match", "2026-12-16T01:00:00.0000000+00:00", "exact");
            for (var i = 100; i < 160; i++)
                await Insert(i, "other", "newer", "2026-12-18T00:00:00.0000000+00:00", "other");
            await Insert(200, "other", "prefix", "2026-12-16T01:00:00.0000000+00:00", "exact-extra");
            await Insert(201, "boundary-actor", "before-start", "2026-12-15T14:59:59.9999999+00:00", "boundary");
            await Insert(202, "boundary-actor", "at-start", "2026-12-15T15:00:00.0000000+00:00", "boundary");
            await Insert(203, "boundary-actor", "at-end-before", "2026-12-16T14:59:59.9999999+00:00", "boundary");
            await Insert(204, "boundary-actor", "at-end", "2026-12-16T15:00:00.0000000+00:00", "boundary");
            await Insert(205, "boundary-actor-extra", "other-actor", "2026-12-16T01:00:00.0000000+00:00", "boundary");
            await Insert(206, "extremes", "earliest", "0001-01-01T00:00:00.0000000+00:00", "extremes");
            await Insert(207, "extremes", "latest-in-day", "9999-12-31T14:59:59.9999999+00:00", "extremes");
            await Insert(208, "extremes", "after-latest", "9999-12-31T15:00:00.0000000+00:00", "extremes");
            await Insert(209, "historical", "before-gap", "1948-05-01T14:59:59.9999999+00:00", "historical");
            await Insert(210, "historical", "after-gap", "1948-05-01T15:00:00.0000000+00:00", "historical");
        }

        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name
            ?? throw new InvalidOperationException("Could not determine build configuration.");
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var dll = Path.Combine(root, "src", "api", "bin", configuration, "net10.0", "Saas.Api.dll");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.Combine(root, "src", "api"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add("http://127.0.0.1:0");
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__Saas"] = connectionString;
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            const string marker = "Now listening on: ";
            var index = e.Data?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
            if (index >= 0 && e.Data is { } line) ready.TrySetResult(line[(index + marker.Length)..].Trim());
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };
        process.Exited += (_, _) => ready.TrySetException(new InvalidOperationException("API process exited before readiness."));
        if (!process.Start()) throw new InvalidOperationException("Could not start API process.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        apiUrl = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        using var health = new HttpClient { BaseAddress = new Uri(apiUrl) };
        using var response = await health.GetAsync("/health/ready");
        response.EnsureSuccessStatusCode();
    }

    public async Task<HttpClient> Login(string role)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
        {
            BaseAddress = new Uri(apiUrl ?? throw new InvalidOperationException("API is not ready.")),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/dev/session")
        {
            Content = JsonContent.Create(new { role }),
        };
        request.Headers.Add("Origin", "http://localhost:5173");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return client;
    }

    public async Task DisposeAsync()
    {
        if (process is not null)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            process.Dispose();
        }
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
