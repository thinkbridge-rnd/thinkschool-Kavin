using System.Net.Http.Json;
using Xunit;

namespace KeyGate.Tests.Integration;

internal sealed record ClientDto(Guid Id, string Name, long Version);

internal sealed record KeyCreatedDto(Guid KeyId, string ApiKey, DateTimeOffset? ExpiresAtUtc);

internal sealed record KeyValidatedDto(Guid ClientId, Guid KeyId, DateTimeOffset? ExpiresAtUtc);

// Small wrappers so each test reads as the scenario it checks, not as HTTP plumbing.
internal static class AccessTestHelpers
{
    public static async Task<ClientDto> RegisterClientAsync(HttpClient developer, string name = "Billing service")
    {
        var response = await developer.PostAsJsonAsync("/clients", new { name }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ClientDto>(TestContext.Current.CancellationToken))!;
    }

    public static Task<HttpResponseMessage> CreateKeyAsync(
        HttpClient developer, Guid clientId, DateTimeOffset? expiresAtUtc = null) =>
        developer.PostAsJsonAsync($"/clients/{clientId}/keys", new { expiresAtUtc }, TestContext.Current.CancellationToken);

    public static async Task<KeyCreatedDto> CreateKeyOkAsync(
        HttpClient developer, Guid clientId, DateTimeOffset? expiresAtUtc = null)
    {
        var response = await CreateKeyAsync(developer, clientId, expiresAtUtc);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<KeyCreatedDto>(TestContext.Current.CancellationToken))!;
    }

    public static Task<HttpResponseMessage> RevokeKeyAsync(HttpClient developer, Guid clientId, Guid keyId) =>
        developer.DeleteAsync($"/clients/{clientId}/keys/{keyId}", TestContext.Current.CancellationToken);

    public static Task<HttpResponseMessage> ValidateKeyAsync(HttpClient caller, string? apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/keys/validate");
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        return caller.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
