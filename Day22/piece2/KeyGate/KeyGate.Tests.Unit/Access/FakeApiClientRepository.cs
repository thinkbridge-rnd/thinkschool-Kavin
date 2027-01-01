using KeyGate.Access.Application;
using KeyGate.Access.Domain;

namespace KeyGate.Tests.Unit.Access;

// Hand-written fake: it records what the service asked for, and can simulate a lost
// optimistic-concurrency race on save.
internal sealed class FakeApiClientRepository : IApiClientRepository
{
    private readonly Dictionary<Guid, ApiClient> _clients = [];

    public List<string> LookedUpKeyHashes { get; } = [];

    public int SaveCount { get; private set; }

    public Exception? ExceptionOnSave { get; set; }

    public void Seed(ApiClient client) => _clients[client.Id] = client;

    public Task AddAsync(ApiClient client, CancellationToken cancellationToken)
    {
        _clients[client.Id] = client;
        SaveCount++;
        return Task.CompletedTask;
    }

    public Task<ApiClient?> FindByIdAsync(Guid clientId, CancellationToken cancellationToken) =>
        Task.FromResult(_clients.GetValueOrDefault(clientId));

    public Task<ApiClient?> FindByKeyHashAsync(string keyHash, CancellationToken cancellationToken)
    {
        LookedUpKeyHashes.Add(keyHash);
        var client = _clients.Values.FirstOrDefault(
            candidate => candidate.Keys.Any(key => key.KeyHash == keyHash));
        return Task.FromResult(client);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        if (ExceptionOnSave is not null)
        {
            throw ExceptionOnSave;
        }

        SaveCount++;
        return Task.CompletedTask;
    }
}
