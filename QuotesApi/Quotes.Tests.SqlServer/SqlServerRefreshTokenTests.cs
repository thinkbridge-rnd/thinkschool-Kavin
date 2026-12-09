using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Login, rotation, reuse detection and logout on SQL Server. Here the explicit
// transaction is READ COMMITTED (no up-front write lock as on SQLite), so these tests
// check the persisted tokens, not only the HTTP status codes.
public sealed class SqlServerRefreshTokenTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private const string Email = "ada@example.test";
    // Random per test, like QuotesApiFactory's test user; never a fixed literal.
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_WithDifferentlyCasedAndPaddedEmail_FindsTheNormalizedUser()
    {
        // Arrange: users are stored with User.NormalizeEmail (trimmed, lower case)
        await _factory.CreateUserAsync(Email, _password, Ct);
        using var client = _factory.CreateClient();

        // Act
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("  Ada@EXAMPLE.test ", _password), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.WithDbContextAsync(db => db.Users.Select(user => user.Email).SingleAsync(Ct)))
            .Should().Be(Email);
    }

    [Fact]
    public async Task Refresh_ThenReuseOfTheReplacedToken_Returns401AndRevokesTheWholeFamily()
    {
        // Arrange
        var (client, login) = await LoginAsync();
        using var _ = client;
        using var rotated = await RefreshAsync(client, login.RefreshToken);
        rotated.StatusCode.Should().Be(HttpStatusCode.OK);

        // Act: the old token is presented again, as a stolen copy would be
        using var reused = await RefreshAsync(client, login.RefreshToken);

        // Assert
        reused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var family = await LoadFamilyAsync(login.RefreshToken);
        family.Should().HaveCount(2);
        family.Should().OnlyContain(token => token.RevokedAt != null, "reuse detection revokes every token in the family");
        family.Count(token => token.IsActive(_factory.Clock.UtcNow)).Should().Be(0);
    }

    [Fact]
    public async Task Refresh_SameTokenConcurrently_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains()
    {
        // Arrange
        var (client, login) = await LoginAsync();
        using var _ = client;
        _factory.SaveGate.Arm();

        // Act: both requests read the token, then write at the same moment
        var responses = await Task.WhenAll(RefreshAsync(client, login.RefreshToken), RefreshAsync(client, login.RefreshToken));

        // Assert: the loser's UPDATE matches no row (RevokedAt concurrency token), it
        // retries, sees the replaced token and revokes the family. No 500, no deadlock.
        responses.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Unauthorized]);
        var family = await LoadFamilyAsync(login.RefreshToken);
        family.Should().HaveCount(2, "the original and exactly one replacement");
        family.Count(token => token.IsActive(_factory.Clock.UtcNow)).Should().Be(0);
        foreach (var response in responses)
            response.Dispose();
    }

    [Fact]
    public async Task Refresh_SameTokenThreeTimesConcurrently_OneSucceedsTheOthersAre401AndNoActiveTokenRemains()
    {
        // Arrange: group 1 holds the three first saves, so all three requests write at the
        // same moment; one rotates, two conflict and retry. Group 2 holds those two retries'
        // saves, so both revoke the family at the same moment too: the worst case for the
        // single retry in RefreshTokenService. Bounded: a group that never fills times out.
        var (client, login) = await LoginAsync();
        using var _ = client;
        _factory.SaveGate.Arm(3, 2);

        // Act
        var responses = await Task.WhenAll(
            RefreshAsync(client, login.RefreshToken),
            RefreshAsync(client, login.RefreshToken),
            RefreshAsync(client, login.RefreshToken));

        // Assert: the database first, so a status mismatch still shows the security state
        var family = await LoadFamilyAsync(login.RefreshToken);
        var original = family.Single(token => token.Token == TokenService.HashRefreshToken(login.RefreshToken));
        family.Should().HaveCount(2, "the original and exactly one committed replacement");
        original.ReplacedByToken.Should().Be(family.Single(token => token != original).Token);
        family.Count(token => token.IsActive(_factory.Clock.UtcNow)).Should().Be(0, "reuse detection revoked the family");
        responses.Select(response => response.StatusCode).Should().NotContain(HttpStatusCode.InternalServerError);
        responses.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized],
                "refresh failures share one answer (401), whatever the race");
        foreach (var response in responses)
            response.Dispose();
    }

    [Fact]
    public async Task Logout_AtASubMillisecondTime_StoresRevokedAtAndExpiresAtWithFullPrecision()
    {
        // Arrange
        var now = _factory.Clock.UtcNow;
        (now.Ticks % TimeSpan.TicksPerMillisecond).Should().NotBe(0, "the test needs a sub-millisecond time");
        var (client, login) = await LoginAsync();
        using var _ = client;

        // Act: RevokedAt is also a concurrency token, so a precision loss would show up
        // as a conflict on later writes.
        using var response = await client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshTokenRequest(login.RefreshToken), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var token = (await LoadFamilyAsync(login.RefreshToken)).Single();
        token.RevokedAt.Should().NotBeNull();
        token.RevokedAt!.Value.UtcTicks.Should().Be(now.UtcTicks);
        token.RevokedAt.Value.Offset.Should().Be(now.Offset);
        token.ExpiresAt.UtcTicks.Should().Be((now + TimeSpan.FromDays(7)).UtcTicks);
    }

    [Fact]
    public async Task Refresh_WhenCommitFails_RollsBackAndLeavesTheOriginalTokenActiveWithNoReplacement()
    {
        // Arrange
        var (client, login) = await LoginAsync();
        using var _ = client;
        _factory.CommitFailure.Arm();

        // Act: the UPDATE and the INSERT have run on the server when COMMIT fails
        using var failed = await RefreshAsync(client, login.RefreshToken);

        // Assert: nothing of the rotation was committed
        failed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var family = await LoadFamilyAsync(login.RefreshToken);
        var original = family.Should().ContainSingle().Subject;
        original.ReplacedByToken.Should().BeNull();
        original.RevokedAt.Should().BeNull();

        // ...and the original token still works, so the user is not locked out
        using var retried = await RefreshAsync(client, login.RefreshToken);
        retried.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<(HttpClient Client, LoginResponse Login)> LoginAsync()
    {
        await _factory.CreateUserAsync(Email, _password, Ct);
        var client = _factory.CreateClient();
        return (client, await _factory.LoginAsync(client, Email, _password, Ct));
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(refreshToken), Ct);

    // Read with a new DbContext, so the values come from SQL Server, not from a cache.
    private async Task<List<RefreshToken>> LoadFamilyAsync(string rawToken)
    {
        var hash = TokenService.HashRefreshToken(rawToken);
        return await _factory.WithDbContextAsync(async db =>
        {
            var familyId = await db.RefreshTokens.Where(t => t.Token == hash).Select(t => t.FamilyId).SingleAsync(Ct);
            return await db.RefreshTokens.AsNoTracking().Where(t => t.FamilyId == familyId).ToListAsync(Ct);
        });
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
