using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Quotes.Tests.Integration.Resilience;

// A real HTTPS server on 127.0.0.1 and an ephemeral port (Kestrel, actual TCP and TLS; not
// TestServer and not a mocked handler). It stands in for the outbound dependency:
//   GET /resource                                        a plain dependency endpoint
//   GET /{tenant}/v2.0/.well-known/openid-configuration   OpenID Connect discovery document
//   GET /{tenant}/discovery/v2.0/keys                      JWKS with the TEST public key
// Behaviour is controlled per request: queue failures or delays for the next N requests,
// or set a default (persistent failure, then recovery). Requests are counted so a test can
// prove an open circuit never reached the dependency.
//
// TLS: a self-signed certificate created in memory for this server only. Clients pin its
// exact hash (PinnedHandler); certificate validation is not disabled for anything else, and
// the private key never leaves memory.
internal sealed class LoopbackServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly X509Certificate2 _certificate;
    private volatile RsaSecurityKey[] _publicKeys = [];
    private readonly ConcurrentQueue<Behavior> _queue = new();
    private readonly ConcurrentQueue<RecordedRequest> _requests = new();
    private Behavior _default = Behavior.Ok;
    private readonly TaskCompletionSource _bodyGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private LoopbackServer(WebApplication app, X509Certificate2 certificate, Uri baseAddress)
    {
        _app = app;
        _certificate = certificate;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    // https://127.0.0.1:port/{tenant}/v2.0, what EntraId:Instance + TenantId produce.
    public string Authority(string tenantId) => $"{BaseAddress.ToString().TrimEnd('/')}/{tenantId}/v2.0";

    public IReadOnlyList<RecordedRequest> Requests => _requests.ToArray();

    public int RequestCount(string? pathContains = null) =>
        _requests.Count(r => pathContains is null || r.Path.Contains(pathContains, StringComparison.Ordinal));

    // The next `count` requests answer with this status (any path).
    public void FailNext(int count, HttpStatusCode status)
    {
        for (int i = 0; i < count; i++) _queue.Enqueue(new Behavior(status, TimeSpan.Zero));
    }

    // The next `count` requests wait this long before answering 200 (or until the client gives up).
    public void DelayNext(int count, TimeSpan delay)
    {
        for (int i = 0; i < count; i++) _queue.Enqueue(new Behavior(HttpStatusCode.OK, delay));
    }

    // The next request gets its status line and headers at once and its body only after
    // ReleaseBodies(): a response that is still "in flight" while the test does other things.
    // Controlled by a gate, not by time.
    public void HoldNextBody() => _queue.Enqueue(new Behavior(HttpStatusCode.OK, TimeSpan.Zero, HoldBody: true));

    public void ReleaseBodies() => _bodyGate.TrySetResult();

    public void FailAlways(HttpStatusCode status) => _default = new Behavior(status, TimeSpan.Zero);

    public void Heal() => _default = Behavior.Ok;

    // Publishes the public halves of test signing keys as the JWKS (replacing any earlier
    // set, which is how a key rotation is simulated). The server never gets a private key,
    // so it can serve keys but never sign with them.
    public void PublishKeys(params RsaSecurityKey[] signingKeys) =>
        _publicKeys = signingKeys
            .Select(key => new RsaSecurityKey(key.Rsa.ExportParameters(includePrivateParameters: false)) { KeyId = key.KeyId })
            .ToArray();

    public static async Task<LoopbackServer> StartAsync()
    {
        var certificate = CreateCertificate();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));

        var app = builder.Build();
        LoopbackServer? server = null;
        app.Run(context => server!.HandleAsync(context));
        await app.StartAsync();

        var address = new Uri(app.Urls.First());
        server = new LoopbackServer(app, certificate, address);
        return server;
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        _requests.Enqueue(new RecordedRequest(
            context.Request.Method,
            path,
            context.Request.Headers.ContainsKey("Authorization"),
            context.Request.Headers.UserAgent.ToString()));

        var behavior = _queue.TryDequeue(out var queued) ? queued : _default;
        if (behavior.Delay > TimeSpan.Zero)
        {
            try { await Task.Delay(behavior.Delay, context.RequestAborted); }
            catch (OperationCanceledException) { return; } // the client gave up: nothing to answer
        }

        if (behavior.Status != HttpStatusCode.OK)
        {
            context.Response.StatusCode = (int)behavior.Status;
            return;
        }

        context.Response.ContentType = "application/json";
        const string discoverySuffix = "/.well-known/openid-configuration";
        if (path.EndsWith(discoverySuffix, StringComparison.Ordinal))
        {
            string tenantRoot = BaseAddress.ToString().TrimEnd('/') + path[..path.LastIndexOf("/v2.0", StringComparison.Ordinal)];
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object>
            {
                ["issuer"] = tenantRoot + "/v2.0",
                ["jwks_uri"] = tenantRoot + "/discovery/v2.0/keys",
                ["authorization_endpoint"] = tenantRoot + "/oauth2/v2.0/authorize",
                ["token_endpoint"] = tenantRoot + "/oauth2/v2.0/token",
                ["response_types_supported"] = new[] { "id_token" },
                ["subject_types_supported"] = new[] { "pairwise" },
                ["id_token_signing_alg_values_supported"] = new[] { "RS256" }
            });
        }
        else if (path.EndsWith("/discovery/v2.0/keys", StringComparison.Ordinal) && _publicKeys.Length > 0)
        {
            await context.Response.WriteAsJsonAsync(new
            {
                keys = _publicKeys.Select(key =>
                {
                    var p = key.Parameters;
                    return new
                    {
                        kty = "RSA", use = "sig", alg = "RS256", kid = key.KeyId,
                        n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent)
                    };
                }).ToArray()
            });
        }
        else
        {
            if (behavior.HoldBody)
            {
                await context.Response.Body.FlushAsync(context.RequestAborted); // headers go out now
                try { await _bodyGate.Task.WaitAsync(context.RequestAborted); }
                catch (OperationCanceledException) { return; }
            }
            await context.Response.WriteAsync("{\"ok\":true}");
        }
    }

    // Requests sent through each primary handler this server produced, oldest first. One
    // entry per handler chain IHttpClientFactory built, so a test can see which chain carried
    // which request (and therefore that a rotation really switched chains).
    public IReadOnlyList<int> RequestsPerHandlerChain
    {
        get { lock (_chains) return _chains.Select(c => Volatile.Read(ref c.Requests)).ToList(); }
    }

    private readonly List<ChainCounter> _chains = [];

    private sealed class ChainCounter { public int Requests; public volatile bool Disposed; }

    private sealed class CountingHandler(ChainCounter counter, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref counter.Requests);
            return base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            counter.Disposed = true;
            base.Dispose(disposing);
        }
    }

    // Whether each primary handler (same order as RequestsPerHandlerChain) has been disposed.
    public IReadOnlyList<bool> HandlerChainsDisposed
    {
        get { lock (_chains) return _chains.Select(c => c.Disposed).ToList(); }
    }

    // A new primary handler that trusts exactly this server's certificate and nothing else.
    public HttpMessageHandler PinnedHandler()
    {
        byte[] pinned = _certificate.GetCertHash(HashAlgorithmName.SHA256);
        var socketsHandler = new SocketsHttpHandler
        {
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null
                    && CryptographicOperations.FixedTimeEquals(
                        new X509Certificate2(certificate).GetCertHash(HashAlgorithmName.SHA256), pinned)
            }
        };
        var counter = new ChainCounter();
        lock (_chains) _chains.Add(counter);
        return new CountingHandler(counter, socketsHandler);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=quotes-loopback-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        using var selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(selfSigned.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _certificate.Dispose();
    }

    private sealed record Behavior(HttpStatusCode Status, TimeSpan Delay, bool HoldBody = false)
    {
        public static readonly Behavior Ok = new(HttpStatusCode.OK, TimeSpan.Zero);
    }
}

internal sealed record RecordedRequest(string Method, string Path, bool HadAuthorizationHeader, string UserAgent);
