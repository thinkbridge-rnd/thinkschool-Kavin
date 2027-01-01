using System.Net;
using FluentAssertions;
using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KeyGate.Tests.Integration;

// The three-active-key limit must hold even when two requests race. A temporary file database
// is used because that is how SQLite really handles two writers (see KeyGateApiFactory).
public sealed class AccessConcurrencyTests : IAsyncLifetime
{
    private readonly KeyGateApiFactory _factory = new(useFileDatabase: true);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task CreateKey_TwoRequestsRaceForTheLastFreeSlot_ExactlyOneSucceedsAndTheLimitHolds()
    {
        using var developer = _factory.CreateClientFor(Guid.NewGuid());
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);

        // Both requests see two active keys and want the third. Whichever interleaving
        // happens, the loser gets 409: either its save is rejected because the version moved
        // (lost update), or it loads after the winner and sees the limit reached.
        var results = await Task.WhenAll(
            AccessTestHelpers.CreateKeyAsync(developer, registered.Id),
            AccessTestHelpers.CreateKeyAsync(developer, registered.Id));

        results.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        var stored = await _factory.WithDatabaseAsync(db => db.ApiClients
            .AsNoTracking().Include(c => c.Keys)
            .SingleAsync(c => c.Id == registered.Id, TestContext.Current.CancellationToken));
        stored.CountActiveKeys(_factory.Clock.UtcNow).Should().Be(ApiClient.MaxActiveKeys);
        stored.Keys.Should().HaveCount(3);
        stored.Version.Should().Be(3);
    }
}
