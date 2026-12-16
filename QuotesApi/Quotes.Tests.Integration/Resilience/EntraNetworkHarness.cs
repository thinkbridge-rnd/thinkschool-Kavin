using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.Integration.Resilience;

// The REAL QuotesApi (WebApplicationFactory, real middleware, DI, JwtBearer) with Entra
// metadata and JWKS downloaded over real HTTPS from a loopback server, through the API's own
// "entra-metadata" resilience pipeline. Nothing about resilience is replaced: only the
// remote host (EntraId:Instance) and the one TLS certificate it is allowed to present.
internal sealed class EntraNetworkHarness : IAsyncDisposable
{
    // Fast, bounded values so a failing test ends in seconds, set the same way an operator
    // would (configuration keys), which also exercises the settings binding in the real host.
    public static readonly IReadOnlyDictionary<string, string?> FastResilience = new Dictionary<string, string?>
    {
        ["HttpResilience:InitialRetryDelay"] = "00:00:00.020",
        ["HttpResilience:MaxRetryDelay"] = "00:00:00.100",
        ["HttpResilience:AttemptTimeout"] = "00:00:00.500",
        ["HttpResilience:TotalTimeout"] = "00:00:05",
        ["HttpResilience:BreakerMinimumThroughput"] = "4",
        ["HttpResilience:BreakerBreakDuration"] = "00:00:00.800",
    };

    private EntraNetworkHarness(LoopbackServer server, QuotesApiFactory factory)
    {
        Server = server;
        Factory = factory;
        Client = factory.CreateClient();
    }

    public LoopbackServer Server { get; }
    public QuotesApiFactory Factory { get; }
    public HttpClient Client { get; }

    public static async Task<EntraNetworkHarness> StartAsync(
        IReadOnlyDictionary<string, string?>? extraSettings = null, bool collectSpans = false,
        Action<IServiceCollection, LoopbackServer>? extraServices = null)
    {
        var server = await LoopbackServer.StartAsync();
        var settings = new Dictionary<string, string?>(FastResilience)
        {
            ["EntraId:Instance"] = server.BaseAddress.ToString()
        };
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
            settings[key] = value;

        var factory = new QuotesApiFactory
        {
            InMemoryEntraMetadata = false,
            CollectSpans = collectSpans,
            SettingOverrides = settings,
            ConfigureServices = services =>
            {
                // The app's own named client and pipeline stay as registered; only the
                // socket-level handler is replaced so TLS trusts this one certificate.
                services.AddHttpClient(EntraMetadataHttpClient.Name)
                    .ConfigurePrimaryHttpMessageHandler(server.PinnedHandler);
                extraServices?.Invoke(services, server);
            }
        };
        server.PublishKeys(factory.EntraSigningKey);

        try
        {
            return new EntraNetworkHarness(server, factory);
        }
        catch
        {
            await factory.DisposeAsync();
            await server.DisposeAsync();
            throw;
        }
    }

    public string Authority => Server.Authority(QuotesApiFactory.EntraTenantId);

    // A valid token for this API, issued by the loopback "tenant".
    public string CreateToken(SecurityKey? key = null, string? audience = null) =>
        TestJwt.CreateEntra(Factory, issuer: Authority, key: key, audience: audience ?? QuotesApiFactory.EntraClientId);

    public Task<HttpResponseMessage> PostQuoteAsync(string token, CancellationToken ct, string? traceparent = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "A protected quote."))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (traceparent is not null) request.Headers.Add("traceparent", traceparent);
        return Client.SendAsync(request, ct);
    }

    // The resilience log lines the running application wrote (category QuotesApi.HttpResilience).
    public IReadOnlyList<LogEvent> ResilienceLogs => Factory.Logs.Events
        .Where(e => CapturingLogSink.CategoryOf(e) == HttpResilience.LoggerCategory)
        .ToList();

    public static string Prop(LogEvent logEvent, string name) => CapturingLogSink.ValueOf(logEvent, name) ?? "";

    public static RsaSecurityKey NewUnrelatedKey(string keyId) => new(RSA.Create(2048)) { KeyId = keyId };

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await Server.DisposeAsync();
    }
}
