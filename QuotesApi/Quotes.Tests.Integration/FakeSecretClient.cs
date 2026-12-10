using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Azure;
using Azure.Core;
using Azure.Security.KeyVault.Secrets;

namespace Quotes.Tests.Integration;

// Stands in for the API's Key Vault client, so no test ever signs in to Azure or reads a
// real vault. Azure SDK clients are designed for this: a protected constructor and
// virtual methods. Only the single-secret read is supported; anything else fails loudly.
internal sealed class FakeSecretClient : SecretClient
{
    private readonly Func<string, KeyVaultSecret> _read;
    private readonly ConcurrentQueue<string> _requestedNames = new();

    // Tests that enable Azure Monitor always create one of these first. The exporter also
    // reports its own usage ("statsbeat") to a Microsoft endpoint; switching that off
    // before any host starts keeps every test's traffic on this machine.
    static FakeSecretClient()
    {
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_SDKSTATS_DISABLED", "true");
    }

    private FakeSecretClient(Func<string, KeyVaultSecret> read) => _read = read;

    public IReadOnlyList<string> RequestedNames => _requestedNames.ToArray();

    public static FakeSecretClient Returning(string value) =>
        new(name => SecretModelFactory.KeyVaultSecret(new SecretProperties(name), value));

    public static FakeSecretClient Throwing(Exception failure) => new(_ => throw failure);

    // Both overloads: which one a call binds to depends on its arguments (4.12.0 added
    // outContentType), and the base class methods would fail without a real pipeline.
    public override Response<KeyVaultSecret> GetSecret(
        string name, string? version = null, CancellationToken cancellationToken = default)
    {
        _requestedNames.Enqueue(name);
        return Response.FromValue(_read(name), new StubResponse());
    }

    public override Response<KeyVaultSecret> GetSecret(
        string name, string? version = null, SecretContentType? outContentType = null,
        CancellationToken cancellationToken = default) =>
        GetSecret(name, version, cancellationToken);

    public override Task<Response<KeyVaultSecret>> GetSecretAsync(
        string name, string? version = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API reads its secret with the synchronous GetSecret.");

    public override Task<Response<KeyVaultSecret>> GetSecretAsync(
        string name, string? version = null, SecretContentType? outContentType = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API reads its secret with the synchronous GetSecret.");

    public override Pageable<SecretProperties> GetPropertiesOfSecrets(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API must never list the vault.");

    public override AsyncPageable<SecretProperties> GetPropertiesOfSecretsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API must never list the vault.");

    // The HTTP response Response.FromValue requires; nothing reads it.
    private sealed class StubResponse : Response
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }
        protected override bool TryGetHeaderValues(string name, [NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }
    }
}
