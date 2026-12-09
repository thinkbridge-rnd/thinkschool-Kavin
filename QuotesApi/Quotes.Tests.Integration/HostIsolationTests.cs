using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Proves the isolation every other integration test relies on: each QuotesApiFactory
// is its own in-memory host with its own SQLite file, FakeClock, signing key and test
// user, and nothing leaks between hosts. Each test creates its hosts itself; there is
// no shared fixture.
public sealed class HostIsolationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatedQuote_InOneHost_IsNotVisibleInAnotherHost()
    {
        // Arrange
        await using var first = new QuotesApiFactory();
        await using var second = new QuotesApiFactory();
        using var firstClient = await first.CreateAuthenticatedClientAsync(Ct);
        using var secondClient = second.CreateClient();

        // Act
        using var created = await firstClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Only in the first host."), Ct);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct);
        using var listInSecond = await secondClient.GetAsync("/api/quotes", Ct);
        using var byIdInSecond = await secondClient.GetAsync($"/api/quotes/{quote!.Id}", Ct);

        // Assert
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        (await listInSecond.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct)).Should().BeEmpty();
        byIdInSecond.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FakeClock_AdvancedInOneHost_DoesNotMoveAnotherHostsClock()
    {
        // Arrange: both hosts issue a 15-minute access token at the same fake instant
        await using var advanced = new QuotesApiFactory();
        await using var untouched = new QuotesApiFactory();
        using var advancedClient = await advanced.CreateAuthenticatedClientAsync(Ct);
        using var untouchedClient = await untouched.CreateAuthenticatedClientAsync(Ct);
        var untouchedStart = untouched.Clock.UtcNow;

        // Act
        advanced.Clock.Advance(TimeSpan.FromMinutes(15));
        using var expired = await advancedClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "After expiry."), Ct);
        using var stillValid = await untouchedClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Same instant as before."), Ct);

        // Assert
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        stillValid.StatusCode.Should().Be(HttpStatusCode.Created);
        untouched.Clock.UtcNow.Should().Be(untouchedStart);
        advanced.Clock.UtcNow.Should().Be(untouchedStart.AddMinutes(15));
    }

    [Fact]
    public async Task Tokens_IssuedByOneHost_AreRejectedByAnotherHost()
    {
        // Arrange: each host has its own random signing key and its own users table
        await using var issuer = new QuotesApiFactory();
        await using var other = new QuotesApiFactory();
        using var issuerClient = issuer.CreateClient();
        var login = await issuer.LoginAsync(issuerClient, Ct);
        using var otherClient = other.CreateClient();
        otherClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);

        // Act
        using var create = await otherClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Foreign token."), Ct);
        using var refresh = await otherClient.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshTokenRequest(login.RefreshToken), Ct);

        // Assert
        create.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await using var scope = other.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        (await db.Quotes.IgnoreQueryFilters().CountAsync(Ct)).Should().Be(0);
        (await db.RefreshTokens.CountAsync(Ct)).Should().Be(0);
    }

    [Fact]
    public async Task FreshClient_FromTheSameHost_HasNoAuthenticationButSeesTheHostsData()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var authenticated = await factory.CreateAuthenticatedClientAsync(Ct);
        using var created = await authenticated.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Shared within one host."), Ct);
        using var fresh = factory.CreateClient();

        // Act
        using var list = await fresh.GetAsync("/api/quotes", Ct);
        using var create = await fresh.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "No token."), Ct);

        // Assert
        fresh.DefaultRequestHeaders.Authorization.Should().BeNull();
        (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))
            .Should().ContainSingle().Which.Text.Should().Be("Shared within one host.");
        create.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SqliteDatabase_EachHost_UsesItsOwnFileAndDeletesItOnDispose()
    {
        // Arrange
        var first = new QuotesApiFactory();
        var second = new QuotesApiFactory();
        using var firstClient = first.CreateClient();
        using var secondClient = second.CreateClient();

        // Act
        var firstPath = DatabasePath(first);
        var secondPath = DatabasePath(second);
        var bothExistedWhileRunning = File.Exists(firstPath) && File.Exists(secondPath);
        await first.DisposeAsync();
        await second.DisposeAsync();

        // Assert
        firstPath.Should().NotBe(secondPath);
        Path.GetFileName(firstPath).Should().StartWith("Quotes.Tests.Integration-").And.EndWith(".db");
        bothExistedWhileRunning.Should().BeTrue();
        File.Exists(firstPath).Should().BeFalse();
        File.Exists(secondPath).Should().BeFalse();
    }

    [Fact]
    public async Task ParallelHosts_CreatingQuotesConcurrently_EachSeeOnlyTheirOwnData()
    {
        // Arrange: host i creates i + 1 quotes, all hosts at the same time
        const int hostCount = 6;
        var factories = Enumerable.Range(0, hostCount).Select(_ => new QuotesApiFactory()).ToArray();

        try
        {
            // Act
            var results = await Task.WhenAll(factories.Select(async (factory, index) =>
            {
                using var client = await factory.CreateAuthenticatedClientAsync(Ct);
                for (var n = 0; n <= index; n++)
                {
                    using var created = await client.PostAsJsonAsync(
                        "/api/quotes", new CreateQuoteRequest($"Host {index}", $"Quote {n}"), Ct);
                    created.EnsureSuccessStatusCode();
                }

                using var list = await client.GetAsync("/api/quotes?size=100", Ct);
                return (Index: index, Quotes: await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct));
            }));

            // Assert
            foreach (var (index, quotes) in results)
            {
                quotes.Should().HaveCount(index + 1);
                quotes!.Should().OnlyContain(quote => quote.Author == $"Host {index}");
            }
        }
        finally
        {
            foreach (var factory in factories)
                await factory.DisposeAsync();
        }
    }

    private static string DatabasePath(QuotesApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<QuoteDbContext>().Database.GetDbConnection().DataSource;
    }
}
