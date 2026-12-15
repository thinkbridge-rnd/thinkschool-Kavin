using System.Net.Http.Json;
using System.Text.Json;
using QuotesApi.Client;

// Shows the access token being refreshed automatically. Start the API with a 1-minute
// access token (see Day2/piece7/README.md), then run this. It prints only methods, paths,
// status codes and expiry times, never a token.

var baseAddress = new Uri(Environment.GetEnvironmentVariable("QUOTES_API_URL") ?? "http://localhost:5171");
var email = Environment.GetEnvironmentVariable("QUOTES_EMAIL");
var password = Environment.GetEnvironmentVariable("QUOTES_PASSWORD");
if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("Set QUOTES_EMAIL and QUOTES_PASSWORD (the development seed user).");
    return 1;
}

const int Calls = 8;
var pause = TimeSpan.FromSeconds(20);

var store = new InMemoryTokenStore();
var options = new RefreshingAuthOptions { BaseAddress = baseAddress };

// Redirects are off so a redirect can never carry the bearer token to another host.
var network = new SocketsHttpHandler { AllowAutoRedirect = false };
var handler = new RefreshingAuthHandler(store, options, new ConsoleLogHandler(network));
using var client = new HttpClient(handler) { BaseAddress = baseAddress };
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

async Task<int> CreateAsync(string path, object body, CancellationToken ct)
{
    using var created = await client.PostAsJsonAsync(path, body, ct);
    created.EnsureSuccessStatusCode();
    using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
    return json.RootElement.GetProperty("id").GetInt32();
}

try
{
    await QuotesApiLogin.LoginAsync(client, store, options.TimeProvider, email, password, cts.Token);
    Console.WriteLine($"Logged in. Access token expires at {store.Current!.AccessTokenExpiresAt:HH:mm:ss}Z.");

    // The user's own data, so the ownership check passes: one collection, then in every
    // round one new quote added to it. Adding an item answers 200 OK only for an
    // authenticated owner (401 means the token was rejected, 403 a foreign collection).
    // These are POSTs, which the client never replays, so each refresh below happens
    // before the request is sent, when the token is within 30 s of expiry.
    var collectionId = await CreateAsync("/api/collections", new { name = "Automatic refresh demo" }, cts.Token);
    Console.WriteLine($"Created collection {collectionId} (owned by this user).");

    for (var i = 1; i <= Calls; i++)
    {
        var quoteId = await CreateAsync("/api/quotes", new { author = "Demo", text = $"Quote {i}" }, cts.Token);
        using var response = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId }, cts.Token);
        Console.WriteLine($"Round {i}: add quote {quoteId} to collection {collectionId} returned {(int)response.StatusCode}. " +
            $"Access token expires at {store.Current!.AccessTokenExpiresAt:HH:mm:ss}Z.");

        if (i < Calls)
            await Task.Delay(pause, cts.Token);
    }
}
catch (LoginRequiredException)
{
    Console.Error.WriteLine("The refresh token was rejected. Log in again.");
    return 2;
}
catch (TokenRefreshFailedException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"Could not complete the request: {ex.Message}");
    return 4;
}
catch (OperationCanceledException)
{
    return 130;
}

return 0;

// Prints each request that leaves the client, so the automatic refresh call is visible.
internal sealed class ConsoleLogHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await base.SendAsync(request, ct);
        Console.WriteLine($"  -> {request.Method} {request.RequestUri!.AbsolutePath} {(int)response.StatusCode}");
        return response;
    }
}
