using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// AuthenticationExtensions.SeedDevelopmentUserAsync, which Program runs at startup.
// The factory normally uses the Testing environment so the seed never runs; these
// tests switch to Development (or another environment) on purpose. The seed user's
// email and password are synthetic test values, supplied as in-memory settings in
// place of User Secrets (which the factory removes from every host).
public sealed class DevelopmentUserSeedTests
{
    private const string SeedEmail = "dev.user@example.test";
    private const string SeedLogCategory = "DevelopmentUserSeed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_InDevelopmentWithSeedUserConfigured_CreatesAUserWhoCanLogIn()
    {
        var password = NewPassword();
        await using var factory = SeedFactory(SeedEmail, password);
        using var app = WithEnvironment(factory, "Development");
        using var client = app.CreateClient();

        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(SeedEmail, password), Ct);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var user = Assert.Single(await UsersAsync(app.Services));
        Assert.Equal(SeedEmail, user.Email);
        // Hashed with the production work factor, never stored as given.
        Assert.Matches(@"^\$2[aby]\$12\$", user.PasswordHash);
    }

    [Fact]
    public async Task Startup_InDevelopmentWithSeedUserConfigured_LogsTheUserIdButNeverThePasswordOrHash()
    {
        var password = NewPassword();
        await using var factory = SeedFactory(SeedEmail, password);
        using var app = WithEnvironment(factory, "Development");

        var user = Assert.Single(await UsersAsync(app.Services));

        var seedLogs = factory.Logs.Entries.Where(entry => entry.Category == SeedLogCategory).ToList();
        Assert.Contains(seedLogs, entry => entry.Text.Contains($"Created development user {user.Id}."));
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Text.Contains(password));
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Text.Contains(user.PasswordHash));
    }

    // Production safety: a seed user configured by mistake outside Development (for
    // example inherited SeedUser__* environment variables) must never become a login.
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task Startup_OutsideDevelopmentWithSeedUserConfigured_CreatesNoUser(string environment)
    {
        var password = NewPassword();
        await using var factory = SeedFactory(SeedEmail, password);
        using var app = WithEnvironment(factory, environment);
        using var client = app.CreateClient();

        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(SeedEmail, password), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Empty(await UsersAsync(app.Services));
        // The seed returns before reading any setting, so it writes nothing at all.
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Category == SeedLogCategory);
    }

    [Fact]
    public async Task Startup_SeedUserAlreadyExists_DoesNotCreateADuplicateOrChangeThePassword()
    {
        var firstPassword = NewPassword();
        var secondPassword = NewPassword();
        await using var factory = SeedFactory(SeedEmail, firstPassword);
        using var first = WithEnvironment(factory, "Development");
        var original = Assert.Single(await UsersAsync(first.Services));

        // A restart with the same email (differently cased and padded) and a new
        // password. Both hosts share the factory's database.
        using var second = WithEnvironment(factory, "Development", new Dictionary<string, string?>
        {
            ["SeedUser:Email"] = "  DEV.User@Example.TEST ",
            ["SeedUser:Password"] = secondPassword
        });
        using var client = second.CreateClient();
        using var oldPassword = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(SeedEmail, firstPassword), Ct);
        using var newPassword = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(SeedEmail, secondPassword), Ct);

        var after = Assert.Single(await UsersAsync(second.Services));
        Assert.Equal((original.Id, original.Email, original.PasswordHash), (after.Id, after.Email, after.PasswordHash));
        Assert.Equal(HttpStatusCode.OK, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, newPassword.StatusCode);
    }

    [Fact]
    public async Task Startup_SeedPasswordLongerThan72Utf8Bytes_FailsWithoutCreatingAUser()
    {
        // 25 characters but 75 UTF-8 bytes: BCrypt would silently ignore the last 3.
        var password = new string('€', 25);
        await using var factory = SeedFactory(SeedEmail, password);
        using var app = WithEnvironment(factory, "Development");

        var exception = Assert.ThrowsAny<Exception>(() => app.CreateClient());

        var messages = AllMessages(exception);
        Assert.Contains("SeedUser:Password must be 72 UTF-8 bytes or fewer.", messages);
        Assert.DoesNotContain(password, messages);
        // The factory's own host (Testing, so no seed) shares the database.
        Assert.Empty(await UsersAsync(factory.Services));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Startup_SeedEmailWithoutPassword_CreatesNoUserAndLogsThatNoneIsConfigured(string? password)
    {
        await using var factory = SeedFactory(SeedEmail, password);
        using var app = WithEnvironment(factory, "Development");

        Assert.Empty(await UsersAsync(app.Services));
        Assert.Contains(factory.Logs.Entries, entry =>
            entry.Category == SeedLogCategory && entry.Text.Contains("No development user configured."));
    }

    // ---- Helpers ----

    private static QuotesApiFactory SeedFactory(string email, string? password) => new()
    {
        CaptureAllLogs = true,
        SettingOverrides = new Dictionary<string, string?>
        {
            ["SeedUser:Email"] = email,
            ["SeedUser:Password"] = password
        }
    };

    // Overrides are added after the factory's own settings, so they win.
    private static WebApplicationFactory<Program> WithEnvironment(
        QuotesApiFactory factory, string environment, IReadOnlyDictionary<string, string?>? overrides = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            if (overrides is not null)
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(overrides));
        });

    // Generated per test: no credential is stored in the repository.
    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));

    private static async Task<List<User>> UsersAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Users.AsNoTracking().ToListAsync(Ct);
    }

    private static string AllMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
                messages.AddRange(aggregate.InnerExceptions.Select(inner => inner.Message));
        }

        return string.Join(" | ", messages);
    }
}
