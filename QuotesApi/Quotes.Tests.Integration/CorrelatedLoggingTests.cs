using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.Integration;

// Serilog with correlation: every event written while a request runs carries that
// request's trace id, both as Serilog's own TraceId (@tr) and as the TraceId property
// that TraceIdLogContextMiddleware adds to the LogContext.
public sealed class CorrelatedLoggingTests
{
    private const string CompletionCategory = "Serilog.AspNetCore.RequestLoggingMiddleware";
    private const string SqlCommandCategory = "Microsoft.EntityFrameworkCore.Database.Command";
    private const string SeedEmail = "dev.user@example.test";
    private const string InternalFailureMessage = "Synthetic internal database failure";

    // A constant, not interpolated SQL.
    private const string RejectQuoteInsertSql =
        "CREATE TRIGGER RejectQuoteInsert BEFORE INSERT ON Quotes BEGIN SELECT RAISE(ABORT, '"
        + InternalFailureMessage + "'); END";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateQuote_AppAndCompletionEvents_UseTemplatesWithTypedProperties()
    {
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);

        var quote = await CreateQuoteAsync(client);

        var events = factory.Logs.Events;
        var created = Assert.Single(events, e => e.MessageTemplate.Text == "Created quote {QuoteId}");
        Assert.Equal(quote.Id, Assert.IsType<int>(Scalar(created, "QuoteId")));
        Assert.Equal(typeof(QuotesApi.Repositories.QuoteRepository).FullName, CapturingLogSink.CategoryOf(created));

        var completion = Assert.Single(events, e => IsCompletion(e) && Scalar(e, "RequestPath") as string == "/api/quotes");
        Assert.Equal("HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms",
            completion.MessageTemplate.Text);
        Assert.Equal(LogEventLevel.Information, completion.Level);
        Assert.Equal("POST", Scalar(completion, "RequestMethod"));
        Assert.Equal(201, Assert.IsType<int>(Scalar(completion, "StatusCode")));
        Assert.True(Assert.IsType<double>(Scalar(completion, "Elapsed")) >= 0);
        Assert.Equal(created.TraceId, completion.TraceId);
    }

    [Fact]
    public async Task AddCollectionItem_InDevelopment_EveryEventOfTheRequestSharesOneTraceId()
    {
        var password = NewPassword();
        await using var factory = SeededFactory(password);
        using var app = InEnvironment(factory, "Development");
        using var client = app.CreateClient();
        await LogInAsync(client, password);
        var quote = await CreateQuoteAsync(client);
        var collection = await CreateCollectionAsync(client);
        var before = factory.Logs.Events.Count;

        using (var response = await client.PostAsJsonAsync(
                   $"/api/collections/{collection.Id}/items", new AddCollectionItemRequest(quote.Id), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // TestServer completes the body only after the pipeline (and so the
            // completion event) has finished.
            await response.Content.ReadAsStringAsync(Ct);
        }

        var request = factory.Logs.Events.Skip(before).ToList();
        var traceId = request[0].TraceId;
        Assert.NotNull(traceId);
        Assert.NotEqual(default, traceId.Value);
        Assert.All(request, e =>
        {
            Assert.Equal(traceId, e.TraceId);
            Assert.Equal(traceId.Value.ToHexString(), Scalar(e, LoggingExtensions.TraceIdProperty));
        });

        // Genuine events from three sources: EF Core's SQL logging, the application's
        // repository and the request completion.
        Assert.True(request.Count >= 5, $"Expected at least 5 events, got {request.Count}.");
        Assert.Contains(request, e => CapturingLogSink.CategoryOf(e) == SqlCommandCategory);
        Assert.Contains(request, e => e.MessageTemplate.Text == "Updated collection {CollectionId}"
                                      && Scalar(e, "CollectionId") is int id && id == collection.Id);
        Assert.Contains(request, e => IsCompletion(e) && Scalar(e, "StatusCode") is 200);
    }

    [Fact]
    public async Task ConcurrentRequests_EachRequestsEvents_CarryOnlyItsOwnTraceId()
    {
        const int requestCount = 20;
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var traceIds = Enumerable.Range(0, requestCount).Select(_ => ActivityTraceId.CreateRandom()).ToArray();

        // Each request names its own trace id (W3C traceparent), so its events can be found.
        var quotes = await Task.WhenAll(traceIds.Select(traceId => CreateQuoteAsync(client, traceId)));

        var events = factory.Logs.Events.Where(e => e.TraceId is not null).ToList();
        for (var i = 0; i < requestCount; i++)
        {
            var own = events.Where(e => e.TraceId == traceIds[i]).ToList();
            var created = Assert.Single(own, e => e.MessageTemplate.Text == "Created quote {QuoteId}");
            Assert.Equal(quotes[i].Id, Scalar(created, "QuoteId"));
            Assert.Single(own, e => IsCompletion(e) && Scalar(e, "StatusCode") is 201);
        }

        // The LogContext property never leaks into another request's events.
        Assert.All(events, e => Assert.Equal(e.TraceId!.Value.ToHexString(), Scalar(e, LoggingExtensions.TraceIdProperty)));
        Assert.Equal(requestCount, events.Count(e => e.MessageTemplate.Text == "Created quote {QuoteId}"));
    }

    [Fact]
    public async Task SequentialRequestsWithoutTraceparent_GetDifferentTraceIds()
    {
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);

        await CreateQuoteAsync(client);
        await CreateQuoteAsync(client);

        var traceIds = factory.Logs.Events
            .Where(e => e.MessageTemplate.Text == "Created quote {QuoteId}")
            .Select(e => e.TraceId)
            .ToList();
        Assert.Equal(2, traceIds.Count);
        Assert.All(traceIds, traceId => Assert.NotEqual(default, traceId.GetValueOrDefault()));
        Assert.NotEqual(traceIds[0], traceIds[1]);
    }

    [Fact]
    public async Task UnhandledException_ErrorAndCompletionEvents_ShareTheTraceIdAndReport500()
    {
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        await RejectQuoteInsertsAsync(factory.Services);

        string body;
        using (var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text"), Ct))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            body = await response.Content.ReadAsStringAsync(Ct);
        }

        // The client gets ExceptionMiddleware's generic problem; the internal message
        // reaches only the log.
        var problem = JsonNode.Parse(body)!;
        Assert.Equal(500, problem["status"]!.GetValue<int>());
        Assert.Equal("An unexpected error occurred.", problem["detail"]!.GetValue<string>());
        Assert.DoesNotContain(InternalFailureMessage, body);
        Assert.DoesNotContain("SQLite", body);

        var events = factory.Logs.Events;
        var error = Assert.Single(events, e => e.MessageTemplate.Text == "Unhandled exception for {Method} {Path}");
        Assert.Equal(LogEventLevel.Error, error.Level);
        Assert.IsType<DbUpdateException>(error.Exception);
        Assert.Contains(InternalFailureMessage, error.Exception.ToString());

        var completion = Assert.Single(events, e => IsCompletion(e) && Scalar(e, "StatusCode") is 500);
        Assert.Equal(LogEventLevel.Error, completion.Level);
        // ExceptionMiddleware handled the exception, so it is logged once, not twice.
        Assert.Null(completion.Exception);
        Assert.NotNull(error.TraceId);
        Assert.Equal(error.TraceId, completion.TraceId);
        Assert.Equal(error.TraceId.Value.ToHexString(), Scalar(completion, LoggingExtensions.TraceIdProperty));
    }

    [Fact]
    public async Task InProduction_FailedDatabaseCommand_IsLoggedAsAnErrorWithMaskedParameters()
    {
        await using var factory = new QuotesApiFactory();
        using var app = InEnvironment(factory, "Production");
        using var client = app.CreateClient();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            await users.AddAsync(new User(QuotesApiFactory.TestUserEmail,
                BCrypt.Net.BCrypt.HashPassword(factory.TestUserPassword, 4)), Ct);
        }
        await LogInAsync(client, factory.TestUserPassword, QuotesApiFactory.TestUserEmail);
        await RejectQuoteInsertsAsync(app.Services);
        // Synthetic values that stand in for user data bound as SQL parameters.
        var author = $"synthetic-author-{Guid.NewGuid():N}";
        var text = $"synthetic-text-{Guid.NewGuid():N}";

        using (var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            await response.Content.ReadAsStringAsync(Ct);
        }

        // Routine SQL is below the Warning threshold outside Development, but EF Core's
        // CommandError (Error level) still logs the failing command's text for diagnosis.
        var sql = factory.Logs.Events.Where(e => CapturingLogSink.CategoryOf(e) == SqlCommandCategory).ToList();
        var commandError = Assert.Single(sql);
        Assert.Equal(LogEventLevel.Error, commandError.Level);
        Assert.Equal("Microsoft.EntityFrameworkCore.Database.Command.CommandError",
            Scalar(Assert.IsType<StructureValue>(commandError.Properties["EventId"]), "Name"));
        Assert.Contains("INSERT INTO \"Quotes\"", CapturingLogSink.ValueOf(commandError, "commandText"));
        Assert.Contains("'?'", CapturingLogSink.ValueOf(commandError, "parameters"));
        // EF Core attaches no exception to CommandError; the database's message reaches
        // the log through ExceptionMiddleware, correlated by the same trace id.
        var unhandled = Assert.Single(factory.Logs.Events, e => e.MessageTemplate.Text == "Unhandled exception for {Method} {Path}");
        Assert.Contains(InternalFailureMessage, unhandled.Exception?.ToString());
        Assert.NotNull(commandError.TraceId);
        Assert.Equal(commandError.TraceId, unhandled.TraceId);

        // Sensitive-data logging is off: the bound values appear in no event at all.
        foreach (var (category, entry) in factory.Logs.Entries)
        {
            Assert.False(entry.Contains(author, StringComparison.Ordinal), $"A parameter value was logged by {category}.");
            Assert.False(entry.Contains(text, StringComparison.Ordinal), $"A parameter value was logged by {category}.");
        }
    }

    [Theory]
    [InlineData("Testing")]
    [InlineData("Production")]
    public async Task OutsideDevelopment_SqlCommandsAndAspNetCoreInformation_AreNotLogged(string environment)
    {
        await using var factory = new QuotesApiFactory();
        using var app = InEnvironment(factory, environment);
        using var client = app.CreateClient();
        await factory.EnsureTestUserAsync(Ct);
        await LogInAsync(client, factory.TestUserPassword, QuotesApiFactory.TestUserEmail);
        await CreateQuoteAsync(client);
        // A 401 makes JwtBearer log at Information, which the Warning override must hide.
        client.DefaultRequestHeaders.Authorization = null;
        using (var anonymous = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text"), Ct))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var events = factory.Logs.Events;
        Assert.Contains(events, e => e.MessageTemplate.Text == "Created quote {QuoteId}");
        Assert.DoesNotContain(events, e => CapturingLogSink.CategoryOf(e) == SqlCommandCategory);
        Assert.DoesNotContain(events, e =>
            CapturingLogSink.CategoryOf(e).StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            && e.Level < LogEventLevel.Warning);
        Assert.DoesNotContain(events, e => e.Level < LogEventLevel.Information);
    }

    [Fact]
    public async Task InDevelopment_SqlCommandsAreLoggedAtDebug_AndStartupEventsHaveNoTraceId()
    {
        var password = NewPassword();
        await using var factory = SeededFactory(password);
        using var app = InEnvironment(factory, "Development");
        using var client = app.CreateClient();
        await LogInAsync(client, password);
        await CreateQuoteAsync(client);

        var events = factory.Logs.Events;
        var sql = events.Where(e => CapturingLogSink.CategoryOf(e) == SqlCommandCategory).ToList();
        Assert.Contains(sql, e => e.Level == LogEventLevel.Debug);
        Assert.Contains(sql, e => e.Level == LogEventLevel.Information && e.TraceId is not null);
        // Only the SQL category is lowered: the application and ASP.NET Core keep their levels.
        Assert.DoesNotContain(events, e => e.Level < LogEventLevel.Information && CapturingLogSink.CategoryOf(e) != SqlCommandCategory);
        Assert.DoesNotContain(events, e =>
            CapturingLogSink.CategoryOf(e).StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            && e.Level < LogEventLevel.Warning);

        // Startup runs outside any request: no trace id, no TraceId property.
        var seeded = Assert.Single(events, e => e.MessageTemplate.Text == "Created development user {UserId}.");
        Assert.Null(seeded.TraceId);
        Assert.False(seeded.Properties.ContainsKey(LoggingExtensions.TraceIdProperty));
    }

    [Fact]
    public async Task InDevelopment_LogsNeverContainCredentialsTokensOrConnectionString()
    {
        var password = NewPassword();
        await using var factory = SeededFactory(password);
        using var app = InEnvironment(factory, "Development");
        using var client = app.CreateClient();

        var login = await LogInAsync(client, password);
        await CreateQuoteAsync(client);
        LoginResponse refreshed;
        using (var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(login.RefreshToken), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
            refreshed = (await refresh.Content.ReadFromJsonAsync<LoginResponse>(Ct))!;
        }

        string passwordHash;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            passwordHash = (await db.Users.SingleAsync(Ct)).PasswordHash;
        }

        var entries = factory.Logs.Entries;
        // The SQL that reads and writes users and refresh tokens is in the logs, so the
        // check below covers it (parameter values are masked unless sensitive-data
        // logging is enabled, which it never is).
        Assert.Contains(entries, entry => entry.Category == SqlCommandCategory && entry.Text.Contains("RefreshTokens"));

        string[] secrets =
        [
            password, passwordHash, Convert.ToBase64String(factory.SigningKey),
            login.AccessToken, login.AccessToken.Split('.')[2], refreshed.AccessToken,
            login.RefreshToken, refreshed.RefreshToken,
            TokenService.HashRefreshToken(login.RefreshToken), TokenService.HashRefreshToken(refreshed.RefreshToken),
            factory.DatabaseConnectionString, "Bearer "
        ];
        foreach (var (category, text) in entries)
        foreach (var secret in secrets)
            Assert.False(text.Contains(secret, StringComparison.Ordinal), $"A secret was logged by {category}.");
    }

    [Fact]
    public async Task ParallelHosts_EachHostsSink_ReceivesOnlyItsOwnEvents()
    {
        await using var first = new QuotesApiFactory();
        await using var second = new QuotesApiFactory();
        using var firstClient = await first.CreateAuthenticatedClientAsync(Ct);
        using var secondClient = await second.CreateAuthenticatedClientAsync(Ct);
        var firstTrace = ActivityTraceId.CreateRandom();
        var secondTrace = ActivityTraceId.CreateRandom();

        await Task.WhenAll(CreateQuoteAsync(firstClient, firstTrace), CreateQuoteAsync(secondClient, secondTrace));

        Assert.Contains(first.Logs.Events, e => e.TraceId == firstTrace && IsCompletion(e));
        Assert.Contains(second.Logs.Events, e => e.TraceId == secondTrace && IsCompletion(e));
        Assert.DoesNotContain(first.Logs.Events, e => e.TraceId == secondTrace);
        Assert.DoesNotContain(second.Logs.Events, e => e.TraceId == firstTrace);
    }

    // ---- Helpers ----

    private static object? Scalar(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out var value) && value is ScalarValue scalar ? scalar.Value : null;

    private static object? Scalar(StructureValue structure, string property) =>
        structure.Properties.SingleOrDefault(p => p.Name == property)?.Value is ScalarValue scalar ? scalar.Value : null;

    // Every later quote insert fails inside the database, as a real constraint or
    // storage failure would.
    private static async Task RejectQuoteInsertsAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        await db.Database.ExecuteSqlRawAsync(RejectQuoteInsertSql, Ct);
    }

    private static bool IsCompletion(LogEvent logEvent) => CapturingLogSink.CategoryOf(logEvent) == CompletionCategory;

    // The seed user is created by the real Development startup code.
    private static QuotesApiFactory SeededFactory(string password) => new()
    {
        SettingOverrides = new Dictionary<string, string?>
        {
            ["SeedUser:Email"] = SeedEmail,
            ["SeedUser:Password"] = password
        }
    };

    private static WebApplicationFactory<Program> InEnvironment(QuotesApiFactory factory, string environment) =>
        factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));

    private static async Task<LoginResponse> LogInAsync(HttpClient client, string password, string email = SeedEmail)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>(Ct))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return login;
    }

    private static async Task<QuoteResponse> CreateQuoteAsync(HttpClient client, ActivityTraceId? traceId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "Logs tell the story."))
        };
        if (traceId is { } id)
            request.Headers.Add("traceparent", $"00-{id.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");

        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private static async Task<CollectionResponse> CreateCollectionAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest("Reading"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
    }

    // Generated per test: no credential is stored in the repository.
    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
}
