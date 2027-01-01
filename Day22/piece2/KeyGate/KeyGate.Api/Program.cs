using KeyGate.Access;
using KeyGate.Api.Authentication;
using KeyGate.Notifications;
using KeyGate.SharedKernel;
using KeyGate.Usage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

// Qualified because Microsoft.AspNetCore.Authentication also defines a SystemClock.
builder.Services.AddSingleton<IClock, KeyGate.SharedKernel.SystemClock>();
builder.Services
    .AddAccessModule()
    .AddUsageModule()
    .AddNotificationsModule();
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();

// Production default: no scheme authenticates anyone, so the host is closed (fail-closed).
// The header scheme below exists ONLY in the Development environment, never elsewhere.
var developmentHeaderEnabled = builder.Environment.IsDevelopment();
var authentication = builder.Services.AddAuthentication(
    developmentHeaderEnabled
        ? DevelopmentHeaderAuthenticationHandler.SchemeName
        : NoIdentityAuthenticationHandler.SchemeName);
authentication.AddScheme<AuthenticationSchemeOptions, NoIdentityAuthenticationHandler>(
    NoIdentityAuthenticationHandler.SchemeName, _ => { });
if (developmentHeaderEnabled)
{
    authentication.AddScheme<AuthenticationSchemeOptions, DevelopmentHeaderAuthenticationHandler>(
        DevelopmentHeaderAuthenticationHandler.SchemeName, _ => { });
}

// Secure by default: an endpoint without its own rule requires an authenticated caller.
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();
app.MapAccessEndpoints();

if (developmentHeaderEnabled)
{
    app.Logger.LogWarning(
        "Development header authentication is ON: any caller can act as any developer by sending {Header}. Never run this environment as a deployed service.",
        DevelopmentHeaderAuthenticationHandler.DeveloperHeader);
}

await app.Services.ApplyAccessMigrationsAsync(app.Lifetime.ApplicationStopping);

app.Run();

// Lets the integration tests start the host with WebApplicationFactory<Program>.
public partial class Program;
