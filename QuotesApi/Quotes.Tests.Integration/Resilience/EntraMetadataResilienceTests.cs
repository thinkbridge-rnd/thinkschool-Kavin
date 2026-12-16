using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.Integration.Resilience;

// The actual QuotesApi authentication path against a controlled, real-network metadata
// dependency. Mandatory in CI: loopback only, no Azure, no internet, test-only signing keys.
public sealed class EntraMetadataResilienceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EntraScheme_UsesTheNamedResilientClient_ThroughTheFactoryChainHandler()
    {
        await using var h = await EntraNetworkHarness.StartAsync();

        var options = h.Factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(AuthenticationExtensions.EntraIdScheme);

        // The scheme still downloads (no static configuration) and its backchannel is the
        // handler that resolves the named client's chain from IHttpMessageHandlerFactory.
        Assert.Null(options.Configuration);
        Assert.Equal("FactoryChainHandler", options.BackchannelHttpHandler!.GetType().Name);
        Assert.True(options.RequireHttpsMetadata);
        Assert.Equal(h.Authority, options.Authority);
    }

    [Fact]
    public async Task ValidToken_MetadataAndKeysDownloadedOverRealHttps_Authenticates()
    {
        await using var h = await EntraNetworkHarness.StartAsync();

        using var response = await h.PostQuoteAsync(h.CreateToken(), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, h.Server.RequestCount("/.well-known/openid-configuration"));
        Assert.Equal(1, h.Server.RequestCount("/discovery/v2.0/keys"));
        // The metadata calls carry no credentials: the access token never leaves for the IdP.
        Assert.All(h.Server.Requests, r => Assert.False(r.HadAuthorizationHeader));
        Assert.Empty(h.ResilienceLogs); // healthy dependency: no retry, no circuit event
    }

    [Fact]
    public async Task MetadataIsCached_SecondRequestDoesNotDownloadAgain()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        var token = h.CreateToken();

        using var first = await h.PostQuoteAsync(token, Ct);
        using var second = await h.PostQuoteAsync(token, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, h.Server.RequestCount()); // discovery + keys, once
    }

    [Fact]
    public async Task InvalidTokens_AreStillRejected_WhenMetadataComesFromTheNetwork()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        var otherKey = EntraNetworkHarness.NewUnrelatedKey(QuotesApiFactory.EntraKeyId); // same kid, wrong key

        using var wrongSignature = await h.PostQuoteAsync(h.CreateToken(key: otherKey), Ct);
        using var wrongAudience = await h.PostQuoteAsync(h.CreateToken(audience: "api://someone-else"), Ct);
        using var wrongIssuer = await h.PostQuoteAsync(
            TestJwt.CreateEntra(h.Factory, issuer: QuotesApiFactory.EntraIssuer), Ct);
        using var garbage = await h.PostQuoteAsync("not-a-jwt", Ct);
        using var valid = await h.PostQuoteAsync(h.CreateToken(), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongSignature.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongIssuer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, garbage.StatusCode);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public async Task TransientMetadataFailures_AreRetried_AndSignInStillSucceeds()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        h.Server.FailNext(2, HttpStatusCode.ServiceUnavailable);

        using var response = await h.PostQuoteAsync(h.CreateToken(), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        // discovery: 503, 503, 200; then the keys document: 200
        Assert.Equal(3, h.Server.RequestCount("/.well-known/openid-configuration"));
        Assert.Equal(1, h.Server.RequestCount("/discovery/v2.0/keys"));

        var retries = h.ResilienceLogs.Where(e => EntraNetworkHarness.Prop(e, "Attempt") != "").ToList();
        Assert.Equal(2, retries.Count);
        Assert.All(retries, e =>
        {
            Assert.Equal(LogEventLevel.Warning, e.Level);
            Assert.Equal(EntraMetadataHttpClient.Name, EntraNetworkHarness.Prop(e, "ClientName"));
            Assert.Equal("HTTP 503", EntraNetworkHarness.Prop(e, "Failure"));
            Assert.Equal("3", EntraNetworkHarness.Prop(e, "MaxAttempts"));
        });
        Assert.Equal(["1", "2"], retries.Select(e => EntraNetworkHarness.Prop(e, "Attempt")));
    }

    [Fact]
    public async Task SlowMetadataAttempt_TimesOutAndIsRetried()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        h.Server.DelayNext(1, TimeSpan.FromSeconds(4)); // longer than the 500 ms attempt timeout

        using var response = await h.PostQuoteAsync(h.CreateToken(), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(h.ResilienceLogs, e =>
            EntraNetworkHarness.Prop(e, "Failure") == "TimeoutRejectedException");
        Assert.Contains(h.ResilienceLogs, e => EntraNetworkHarness.Prop(e, "TimeoutMs") == "500");
    }

    [Fact]
    public async Task PersistentMetadataOutage_OpensCircuit_RejectsWithoutContactingTheServer_AndRecovers()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        var token = h.CreateToken();
        h.Server.FailAlways(HttpStatusCode.ServiceUnavailable);

        // One sign-in makes 4 attempts (1 + 3 retries) = the minimum throughput, all failing.
        using var outage = await h.PostQuoteAsync(token, Ct);
        // Fails closed: with no metadata no token can be validated, so nobody is let in.
        Assert.Equal(HttpStatusCode.Unauthorized, outage.StatusCode);
        var contactedDuringOutage = h.Server.RequestCount();
        Assert.Equal(4, contactedDuringOutage);
        Assert.Contains(h.ResilienceLogs, e => e.MessageTemplate.Text.StartsWith("HTTP circuit opened"));

        // While open: failed immediately and the dependency is not contacted at all.
        using var rejected = await h.PostQuoteAsync(token, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"outage: first request -> {(int)outage.StatusCode}, request while circuit open -> {(int)rejected.StatusCode}");
        Assert.Equal(contactedDuringOutage, h.Server.RequestCount());

        // The dependency recovers. After the break duration the next request is the half-open
        // trial; its success closes the circuit and authentication works again.
        h.Server.Heal();
        var recovered = await WaitForAsync(async () =>
        {
            using var attempt = await h.PostQuoteAsync(token, Ct);
            return attempt.StatusCode == HttpStatusCode.Created;
        });

        Assert.True(recovered, "authentication did not recover after the dependency healed");
        Assert.Contains(h.ResilienceLogs, e => e.MessageTemplate.Text.StartsWith("HTTP circuit half-open"));
        Assert.Contains(h.ResilienceLogs, e => e.MessageTemplate.Text.StartsWith("HTTP circuit closed"));
    }

    [Fact]
    public async Task SigningKeyRotation_UnknownKid_RefreshesThroughThePipelineAndValidates()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        using var first = await h.PostQuoteAsync(h.CreateToken(), Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(1, h.Server.RequestCount("/discovery/v2.0/keys"));

        // Entra rotates: a new key (new kid) is published, and the dependency has a blip
        // while the API refreshes its metadata.
        var rotated = EntraNetworkHarness.NewUnrelatedKey("rotated-key-2");
        h.Server.PublishKeys(h.Factory.EntraSigningKey, rotated);
        h.Server.FailNext(1, HttpStatusCode.BadGateway);

        // IdentityModel refreshes metadata in the background after an unknown kid, so the first
        // request after a rotation can still get 401 (library behaviour, unchanged here). The
        // refresh itself goes through the pipeline, so the 502 is retried and a later request
        // validates. Bounded polling, no fixed sleep.
        var rotatedToken = h.CreateToken(key: rotated);
        var accepted = await WaitForAsync(async () =>
        {
            using var attempt = await h.PostQuoteAsync(rotatedToken, Ct);
            return attempt.StatusCode == HttpStatusCode.Created;
        });

        Assert.True(accepted, "a token signed with the rotated key was never accepted");
        Assert.Contains(h.ResilienceLogs, e => EntraNetworkHarness.Prop(e, "Failure") == "HTTP 502");
        Assert.True(h.Server.RequestCount("/.well-known/openid-configuration") >= 2);
    }

    [Fact]
    public async Task EntraBackchannel_AfterTheHandlerLifetime_SendsMetadataRefreshesThroughTheNewChain()
    {
        // HandlerLifetime is the smallest allowed (1 s) so rotation happens within the test.
        await using var h = await EntraNetworkHarness.StartAsync(new Dictionary<string, string?>
        {
            ["HttpResilience:HandlerLifetime"] = "00:00:01"
        });
        using var first = await h.PostQuoteAsync(h.CreateToken(), Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal([2], h.Server.RequestsPerHandlerChain); // discovery + keys on chain #1

        // Wait for the factory to rotate: resolving the chain (what the next metadata request
        // does anyway) creates #2 once #1 has expired. Bounded polling, no fixed sleep.
        var factory = h.Factory.Services.GetRequiredService<System.Net.Http.IHttpMessageHandlerFactory>();
        var rotated = await WaitForAsync(() =>
        {
            _ = factory.CreateHandler(EntraMetadataHttpClient.Name);
            return Task.FromResult(h.Server.RequestsPerHandlerChain.Count >= 2);
        });
        Assert.True(rotated, "the factory never built a second handler chain");

        // Now a key rotation forces a real metadata refresh through the backchannel.
        var rotatedKey = EntraNetworkHarness.NewUnrelatedKey("rotated-key-3");
        h.Server.PublishKeys(h.Factory.EntraSigningKey, rotatedKey);
        var token = h.CreateToken(key: rotatedKey);
        var accepted = await WaitForAsync(async () =>
        {
            using var attempt = await h.PostQuoteAsync(token, Ct);
            return attempt.StatusCode == HttpStatusCode.Created;
        });

        Assert.True(accepted);
        var perChain = h.Server.RequestsPerHandlerChain;
        Assert.Equal(2, perChain[0]); // chain #1 carried only the first download
        Assert.True(perChain[^1] >= 2, "the refresh went through the NEW chain, not a chain cached at startup");
    }

    [Fact]
    public async Task InFlightBackchannelResponse_SurvivesHandlerRotationAndFactoryCleanup()
    {
        await using var h = await EntraNetworkHarness.StartAsync(new Dictionary<string, string?>
        {
            ["HttpResilience:HandlerLifetime"] = "00:00:01"
        });
        // The real backchannel handler JwtBearer uses (FactoryChainHandler), driven directly.
        var handler = h.Factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(AuthenticationExtensions.EntraIdScheme).BackchannelHttpHandler!;
        using var backchannel = new HttpClient(handler, disposeHandler: false);
        var url = new Uri(h.Server.BaseAddress, "/resource");

        // 1. A request whose headers have arrived but whose body is still being held by the server.
        h.Server.HoldNextBody();
        using var inFlight = await backchannel.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, inFlight.StatusCode);

        // 2. The factory rotates (bounded polling), and a new request uses the new chain.
        var factory = h.Factory.Services.GetRequiredService<System.Net.Http.IHttpMessageHandlerFactory>();
        Assert.True(await WaitForAsync(() =>
        {
            _ = factory.CreateHandler(EntraMetadataHttpClient.Name);
            return Task.FromResult(h.Server.RequestsPerHandlerChain.Count >= 2);
        }), "the factory never built a second handler chain");
        using (var fresh = await backchannel.GetAsync(url, Ct))
            Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        var perChain = h.Server.RequestsPerHandlerChain;
        Assert.Equal(1, perChain[0]);
        Assert.True(perChain[^1] >= 1, "the new request must use the rotated chain");

        // 3. Let the factory's cleanup run while the first response is still unread. It disposes
        // an expired chain from a 10 s timer once nothing references it, and GC timing is not
        // under test control, so this waits at most 40 s and records what happened.
        var disposedWhileInFlight = await WaitForAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return Task.FromResult(h.Server.HandlerChainsDisposed[0]);
        }, TimeSpan.FromSeconds(40));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"original chain disposed by the factory while its response body was still in flight: {disposedWhileInFlight}");

        // 4. The body of the original request is still delivered.
        h.Server.ReleaseBodies();
        var body = await inFlight.Content.ReadAsStringAsync(Ct);
        Assert.Equal("{\"ok\":true}", body);
    }

    // Bounded polling (no fixed sleep): at most 10 s, ending as soon as the condition holds.
    internal static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan? bound = null)
    {
        var deadline = DateTime.UtcNow + (bound ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(100, Ct);
        }
        return false;
    }
}
