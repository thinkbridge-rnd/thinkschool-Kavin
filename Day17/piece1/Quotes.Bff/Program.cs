using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Quotes.Bff;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<QuotesApiOptions>()
    .Bind(builder.Configuration.GetSection(QuotesApiOptions.SectionName))
    .Validate(QuotesApiOptions.IsValid,
        "QuotesApi:BaseUrl must be an https URL (http only for loopback), QuotesApi:Scope must end with /.default " +
        "and QuotesApi:TimeoutSeconds must be 1-120.")
    .ValidateOnStart();

var cors = builder.Configuration.GetSection(CorsSettings.SectionName).Get<CorsSettings>() ?? new CorsSettings();
if (cors.AllowedOrigins.Length == 0 || !cors.AllowedOrigins.All(CorsSettings.IsValidOrigin))
{
    throw new InvalidOperationException(
        "Cors:AllowedOrigins must list exact origins such as https://host (no wildcards, no trailing slash).");
}

builder.Services.AddCors(o => o.AddDefaultPolicy(policy => policy
    .WithOrigins(cors.AllowedOrigins)
    .WithMethods("GET", "POST")
    .WithHeaders("Authorization", "Content-Type")));

// Login and quote bodies are tiny; refuse anything larger before it is forwarded.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 16 * 1024);

// Managed Identity only. There is deliberately no client secret, no DefaultAzureCredential
// chain and no anonymous fallback: if the identity is unavailable the request fails with 503.
builder.Services.AddSingleton<TokenCredential>(new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));

builder.Services.AddHttpClient(UpstreamForwarder.ClientName, (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<QuotesApiOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);          // the only host this BFF can reach
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

builder.Services.AddSingleton<UpstreamForwarder>();

var app = builder.Build();
app.UseCors();

app.MapGet("/", () => Results.Ok(new { application = "Quotes BFF" }));
app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "Quotes BFF" }));

var api = app.MapGroup("/api");

// Reads: the BFF authenticates to the API itself with its Managed Identity token and calls the
// dedicated app-only path (/api/service/quotes). The token never reaches the browser.
api.MapGet("/quotes", async (UpstreamForwarder up, HttpContext ctx, int? page, int? size) =>
{
    var (p, s) = (page ?? 1, size ?? 10);
    if (p < 1 || s < 1 || s > UpstreamForwarder.MaxPageSize || (long)(p - 1) * s > int.MaxValue)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["pagination"] = [$"Invalid page or size. Size must be between 1 and {UpstreamForwarder.MaxPageSize}."]
        });
    }
    return await up.ForwardAsManagedIdentityAsync($"api/service/quotes?page={p}&size={s}", ctx.RequestAborted);
});

api.MapGet("/quotes/{id:int}", (UpstreamForwarder up, HttpContext ctx, int id) =>
    up.ForwardAsManagedIdentityAsync($"api/service/quotes/{id}", ctx.RequestAborted));

// User operations: forwarded with the caller's own bearer token. The Managed Identity is never
// used here, so ownership and the can-edit-quotes policy are still decided by the API.
api.MapPost("/quotes", (UpstreamForwarder up, HttpContext ctx) =>
    up.ForwardAsUserAsync("api/quotes", ctx, requireBearer: true));

api.MapPost("/auth/login", (UpstreamForwarder up, HttpContext ctx) =>
    up.ForwardAsUserAsync("api/auth/login", ctx, requireBearer: false));

app.Run();

public partial class Program;
