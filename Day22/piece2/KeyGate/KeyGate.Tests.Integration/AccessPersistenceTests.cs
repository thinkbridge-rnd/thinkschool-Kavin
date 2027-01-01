using FluentAssertions;
using KeyGate.Access.Application;
using KeyGate.Access.Domain;
using KeyGate.Access.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KeyGate.Tests.Integration;

// Persistence behaviour that the HTTP tests cannot show directly: the migration matches the
// model, the version really guards against lost updates, and the schema refuses duplicates.
public sealed class AccessPersistenceTests : IAsyncLifetime
{
    private readonly KeyGateApiFactory _factory = new();
    private readonly Guid _owner = Guid.NewGuid();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task Migrations_OnAFreshDatabase_AreAppliedAndMatchTheModel()
    {
        // Touching Services starts the host, which runs the real MigrateAsync on an empty database.
        var (applied, pendingModelChanges) = await _factory.WithDatabaseAsync(async db => (
            (await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken)).ToList(),
            db.Database.HasPendingModelChanges()));

        applied.Should().ContainSingle().Which.Should().EndWith("_InitialAccess");
        pendingModelChanges.Should().BeFalse("the migration must describe the current model exactly");
    }

    [Fact]
    public async Task Repository_TwoContextsChangeTheSameClient_TheSecondSaveIsRejectedAndNothingIsLost()
    {
        var clientId = await SeedClientAsync();
        await using var scopeA = _factory.Services.CreateAsyncScope();
        await using var scopeB = _factory.Services.CreateAsyncScope();
        var repositoryA = scopeA.ServiceProvider.GetRequiredService<IApiClientRepository>();
        var repositoryB = scopeB.ServiceProvider.GetRequiredService<IApiClientRepository>();
        var ct = TestContext.Current.CancellationToken;

        // Both requests load the client at the same version before either one saves.
        var clientA = (await repositoryA.FindByIdAsync(clientId, ct))!;
        var clientB = (await repositoryB.FindByIdAsync(clientId, ct))!;
        clientA.AddKey(_owner, _factory.Clock.UtcNow);
        clientB.AddKey(_owner, _factory.Clock.UtcNow);

        await repositoryA.SaveChangesAsync(ct);
        var secondSave = () => repositoryB.SaveChangesAsync(ct);

        await secondSave.Should().ThrowAsync<ConcurrencyConflictException>();
        var stored = await _factory.WithDatabaseAsync(db => db.ApiClients
            .AsNoTracking().Include(c => c.Keys).SingleAsync(c => c.Id == clientId, ct));
        stored.Keys.Should().ContainSingle("only the first change was saved");
        stored.Version.Should().Be(1);
    }

    [Fact]
    public async Task Repository_KeyAdditionAndRevocation_SurviveAReloadWithTheSameState()
    {
        var clientId = await SeedClientAsync();
        var ct = TestContext.Current.CancellationToken;
        Guid revokedKeyId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IApiClientRepository>();
            var client = (await repository.FindByIdAsync(clientId, ct))!;
            revokedKeyId = client.AddKey(_owner, _factory.Clock.UtcNow).KeyId;
            client.AddKey(_owner, _factory.Clock.UtcNow, _factory.Clock.UtcNow.AddDays(1));
            client.RevokeKey(_owner, revokedKeyId, _factory.Clock.UtcNow);
            await repository.SaveChangesAsync(ct);
        }

        await using var reloadScope = _factory.Services.CreateAsyncScope();
        var reloaded = (await reloadScope.ServiceProvider.GetRequiredService<IApiClientRepository>()
            .FindByIdAsync(clientId, ct))!;
        reloaded.Version.Should().Be(3);
        reloaded.Keys.Should().HaveCount(2);
        reloaded.Keys.Single(k => k.Id == revokedKeyId).IsRevoked.Should().BeTrue();
        reloaded.CountActiveKeys(_factory.Clock.UtcNow).Should().Be(1);
    }

    [Fact]
    public async Task Database_TwoKeysWithTheSameHash_AreRejectedByTheUniqueIndex()
    {
        var clientId = await SeedClientAsync();
        const string hash = "0000000000000000000000000000000000000000000000000000000000000000";
        var ct = TestContext.Current.CancellationToken;

        var insertTwice = () => _factory.WithDatabaseAsync(async db =>
        {
            await InsertKeyRowAsync(db, clientId, hash, ct);
            await InsertKeyRowAsync(db, clientId, hash, ct);
            return 0;
        });

        await insertTwice.Should().ThrowAsync<Exception>()
            .Where(ex => ex is DbUpdateException || ex.GetType().Name == "SqliteException");
    }

    private async Task<Guid> SeedClientAsync()
    {
        var client = ApiClient.Register(_owner, "Billing", _factory.Clock.UtcNow);
        var ct = TestContext.Current.CancellationToken;
        await _factory.WithDatabaseAsync(async db =>
        {
            await new ApiClientRepository(db).AddAsync(client, ct);
            return 0;
        });
        return client.Id;
    }

    private static Task<int> InsertKeyRowAsync(AccessDbContext db, Guid clientId, string hash, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO access_api_keys (Id, KeyHash, CreatedAtUtc, ApiClientId) VALUES ({Guid.NewGuid()}, {hash}, '2027-01-01 00:00:00+00:00', {clientId})",
            ct);
}
