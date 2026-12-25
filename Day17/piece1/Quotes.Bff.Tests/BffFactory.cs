using System.Net;
using Azure.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Quotes.Bff.Tests;

public sealed record SeenRequest(HttpMethod Method, string PathAndQuery, string? Authorization, string? Body);

public sealed class FakeUpstream : HttpMessageHandler
{
    public const string ManagedIdentityToken = "fake-mi-token";
    public List<SeenRequest> Requests { get; } = [];
    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
        _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add(new SeenRequest(request.Method, request.RequestUri!.PathAndQuery,
            request.Headers.Authorization?.ToString(), body));
        return Respond(request);
    }
}

public sealed class FakeCredential : TokenCredential
{
    public Exception? Failure { get; set; }
    public int Calls { get; private set; }

    public override AccessToken GetToken(TokenRequestContext c, CancellationToken ct) => Issue();
    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext c, CancellationToken ct) => new(Issue());

    private AccessToken Issue()
    {
        Calls++;
        return Failure is null
            ? new AccessToken(FakeUpstream.ManagedIdentityToken, DateTimeOffset.UtcNow.AddHours(1))
            : throw Failure;
    }
}

public sealed class BffFactory : WebApplicationFactory<Program>
{
    public const string AllowedOrigin = "https://wonderful-meadow-0419ae200.4.azurestaticapps.net";
    public FakeUpstream Upstream { get; } = new();
    public FakeCredential Credential { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<TokenCredential>(Credential);
            services.AddHttpClient(UpstreamForwarder.ClientName).ConfigurePrimaryHttpMessageHandler(() => Upstream);
        });
}
