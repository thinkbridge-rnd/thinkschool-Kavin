using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Quotes.Bff;

// Sends requests to the one configured Quotes API host and maps the outcome to the browser.
// Upstream 2xx/4xx responses keep their status and body; failures of the upstream itself or of
// the BFF identity become 502/503/504. Tokens and bodies are never logged.
public sealed class UpstreamForwarder(
    IHttpClientFactory httpClientFactory,
    TokenCredential credential,
    IOptions<QuotesApiOptions> options,
    ILogger<UpstreamForwarder> logger)
{
    public const string ClientName = "QuotesApi";
    public const int MaxPageSize = 100; // PaginationRules.MaxSize in the API

    public async Task<IResult> ForwardAsManagedIdentityAsync(string relativeUrl, CancellationToken ct)
    {
        try
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext([options.Value.Scope]), ct);
            if (string.IsNullOrWhiteSpace(token.Token))
                return Problem("Managed Identity token unavailable.", StatusCodes.Status503ServiceUnavailable);

            using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return await SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is AuthenticationFailedException or CredentialUnavailableException)
        {
            // Exception text can name the identity endpoint, so only the type is logged.
            logger.LogWarning("Managed Identity authentication failed ({Type}).", ex.GetType().Name);
            return Problem("Service authentication failed.", StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception ex) when (IsUpstreamFailure(ex, ct))
        {
            return MapTransportFailure(ex);
        }
    }

    public async Task<IResult> ForwardAsUserAsync(string relativeUrl, HttpContext context, bool requireBearer)
    {
        var ct = context.RequestAborted;
        var authorization = context.Request.Headers.Authorization.ToString();
        var hasBearer = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        // No token, no call: never substituted with the Managed Identity.
        if (requireBearer && !hasBearer)
            return Problem("Authentication required.", StatusCodes.Status401Unauthorized);

        // Only JSON is forwarded, and only the body: no other client header is copied.
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) ||
            !string.Equals(contentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return Problem("Content-Type must be application/json.", StatusCodes.Status415UnsupportedMediaType);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, relativeUrl);
            if (hasBearer)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);

            request.Content = new StreamContent(context.Request.Body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            return await SendAsync(request, ct);
        }
        catch (Exception ex) when (IsUpstreamFailure(ex, ct))
        {
            return MapTransportFailure(ex);
        }
    }

    private async Task<IResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient(ClientName);
        using var response = await client.SendAsync(request, ct);
        var status = (int)response.StatusCode;
        logger.LogInformation("Quotes API returned HTTP {StatusCode}", status);

        // The upstream's own failure is not the caller's error: report a bad gateway.
        if (status >= 500)
            return Problem("Quotes API request failed.", StatusCodes.Status502BadGateway);

        var body = await response.Content.ReadAsStringAsync(ct);
        var mediaType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
        return Results.Content(body, mediaType, statusCode: status);
    }

    private static bool IsUpstreamFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static IResult MapTransportFailure(Exception ex) => ex is HttpRequestException
        ? Problem("Unable to connect to the Quotes API.", StatusCodes.Status502BadGateway)
        : Problem("Upstream request timed out.", StatusCodes.Status504GatewayTimeout);

    private static IResult Problem(string title, int status) => Results.Problem(title: title, statusCode: status);
}
