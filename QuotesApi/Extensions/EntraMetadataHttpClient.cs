using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

// How Entra ID's OpenID Connect discovery document and JWKS reach the resilience pipeline.
//
// JwtBearer builds ONE HttpClient per scheme (from options.BackchannelHttpHandler) and keeps
// it for the life of the process; registering a named HttpClient does not change that.
// Two ways to connect the pipeline were rejected:
//   - options.Backchannel = factory.CreateClient(name): a singleton then holds one handler
//     chain forever, so IHttpClientFactory never rotates it and DNS changes are never seen.
//   - a hand-built SocketsHttpHandler: it would work, but it would duplicate the pipeline
//     instead of reusing the one registered for the named client.
// Instead BackchannelHttpHandler is a thin handler that asks IHttpMessageHandlerFactory for
// the named client's full handler chain (resilience handler included) on every request. The
// factory returns the cached chain until HandlerLifetime expires, then a new one, so the
// JwtBearer client keeps its timeout, user agent and size limit while rotation still works.
public static class EntraMetadataHttpClient
{
    public const string Name = "entra-metadata";

    // Registers the named client with the resilience pipeline. No BaseAddress: JwtBearer
    // supplies absolute metadata and JWKS URLs.
    internal static IHttpClientBuilder AddEntraMetadataHttpClient(this IServiceCollection services) =>
        services.AddHttpClient(Name).AddQuotesResilience();

    // The handler JwtBearer should use as its backchannel.
    internal static HttpMessageHandler CreateBackchannelHandler(IServiceProvider services) =>
        new FactoryChainHandler(services.GetRequiredService<IHttpMessageHandlerFactory>(), Name);

    internal sealed class FactoryChainHandler(IHttpMessageHandlerFactory factory, string clientName)
        : HttpMessageHandler
    {
        // The invoker is created per request and does not own the chain: the factory does, and
        // disposes it after its lifetime expires and nothing references it. disposeHandler:false
        // means disposing the invoker never touches the chain, but the call is awaited inside the
        // using scope anyway, so the invoker and the chain reference stay in scope for the whole
        // call instead of only until the first await.
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(factory.CreateHandler(clientName), disposeHandler: false);
            return await invoker.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}

public static class HttpResilienceRegistration
{
    // Binds "HttpResilience" and validates it when the host starts, so an invalid value
    // stops the application before it serves traffic instead of failing the first sign-in.
    public static IServiceCollection AddQuotesHttpResilience(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<HttpResilienceOptions>()
            .Bind(configuration.GetSection(HttpResilienceOptions.SectionName))
            .ValidateOnStart();
        return services;
    }
}
