using System.Net.Http.Json;

namespace QuotesApi.Client;

public static class QuotesApiLogin
{
    // `client` must use RefreshingAuthHandler, which leaves /api/auth/* anonymous.
    public static async Task LoginAsync(
        HttpClient client, InMemoryTokenStore store, TimeProvider timeProvider,
        string email, string password, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginBody(email, password), ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Login failed with status {(int)response.StatusCode}.", null, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
        store.Set(RefreshingAuthHandler.ToPair(body, timeProvider)
            ?? throw new HttpRequestException("Login returned an unusable token response."));
    }
}
