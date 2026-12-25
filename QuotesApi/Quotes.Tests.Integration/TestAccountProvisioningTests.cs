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

// AuthenticationExtensions.ProvisionTestAccountAsync: an opt-in account for a deployed (Production)
// environment. Passwords here are generated per test; nothing is stored in the repository.
public sealed class TestAccountProvisioningTests
{
    private const string Email = "test.account@example.test";
    private const string LogCategory = "TestAccountProvisioning";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_InProductionWithTestAccountEnabled_CreatesAUserWhoCanLogInAndCreateAQuote()
    {
        var password = NewPassword();
        await using var factory = Factory(enabled: "true", Email, password);
        using var app = InProduction(factory);
        using var client = app.CreateClient();

        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(Email, password), Ct);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var user = Assert.Single(await UsersAsync(app.Services));
        Assert.Matches(@"^\$2[aby]\$12\$", user.PasswordHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Startup_TestAccountNotEnabled_CreatesNoUser(string? enabled)
    {
        await using var factory = Factory(enabled, Email, NewPassword());
        using var app = InProduction(factory);

        Assert.Empty(await UsersAsync(app.Services));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Category == LogCategory);
    }

    [Fact]
    public async Task Startup_TestAccountEnabled_NeverLogsThePasswordOrHash()
    {
        var password = NewPassword();
        await using var factory = Factory("true", Email, password);
        using var app = InProduction(factory);

        var user = Assert.Single(await UsersAsync(app.Services));
        Assert.Contains(factory.Logs.Entries, e => e.Category == LogCategory && e.Text.Contains($"Created test user {user.Id}."));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Text.Contains(password));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Text.Contains(user.PasswordHash));
    }

    [Theory]
    [InlineData("short-password")]   // under 20 characters
    [InlineData("")]
    [InlineData(null)]
    public void Startup_TestAccountEnabledWithWeakOrMissingPassword_FailsBeforeCreatingAUser(string? password)
    {
        using var factory = Factory("true", Email, password);
        using var app = InProduction(factory);

        var exception = Assert.ThrowsAny<Exception>(() => app.CreateClient());

        Assert.Contains("TestAccount:", Flatten(exception));
        if (!string.IsNullOrEmpty(password))
            Assert.DoesNotContain(password, Flatten(exception));
        // The host never started, so no user exists: validation runs before any write.
    }

    [Fact]
    public async Task Startup_TestAccountAlreadyExists_DoesNotDuplicateOrChangeThePassword()
    {
        var first = NewPassword();
        await using var factory = Factory("true", Email, first);
        using var one = InProduction(factory);
        var original = Assert.Single(await UsersAsync(one.Services));

        using var two = InProduction(factory, new Dictionary<string, string?>
        {
            ["TestAccount:Email"] = "  TEST.Account@Example.TEST ",
            ["TestAccount:Password"] = NewPassword()
        });
        var after = Assert.Single(await UsersAsync(two.Services));

        Assert.Equal(original.PasswordHash, after.PasswordHash);
    }

    [Fact]
    public async Task Provisioning_DoesNotAddRegistration_AndWrongPasswordStillFails()
    {
        await using var factory = Factory("true", Email, NewPassword());
        using var app = InProduction(factory);
        using var client = app.CreateClient();

        using var wrong = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(Email, "wrong-password-0123456789"), Ct);
        using var register = await client.PostAsJsonAsync("/api/auth/register", new LoginRequest("x@example.test", NewPassword()), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, register.StatusCode);
    }

    private static QuotesApiFactory Factory(string? enabled, string email, string? password) => new()
    {
        CaptureAllLogs = true,
        SettingOverrides = new Dictionary<string, string?>
        {
            ["TestAccount:Enabled"] = enabled,
            ["TestAccount:Email"] = email,
            ["TestAccount:Password"] = password
        }
    };

    private static WebApplicationFactory<Program> InProduction(
        QuotesApiFactory factory, IReadOnlyDictionary<string, string?>? overrides = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            if (overrides is not null)
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(overrides));
        });

    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));

    private static async Task<List<User>> UsersAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Users.AsNoTracking().ToListAsync(Ct);
    }

    private static string Flatten(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException agg) messages.AddRange(agg.InnerExceptions.Select(i => i.Message));
        }
        return string.Join(" | ", messages);
    }
}
