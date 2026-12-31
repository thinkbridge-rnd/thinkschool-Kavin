using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Middleware;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilogLogging();
builder.Services.AddOpenTelemetryTracing(builder.Configuration);
builder.Services.AddAzureMonitorExport(builder.Configuration, builder.Environment);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddQuoteCaching(builder.Configuration);
builder.Services.AddQuotesHttpResilience(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddBackgroundJobs(builder.Configuration);
builder.Services.AddQuoteMessaging(builder.Configuration);

// Liveness only: no checks are registered, so /health answers 200 "Healthy" while the process
// can serve requests. It does not touch the database, so it cannot slow down or take down
// the probe when the database is busy.
builder.Services.AddHealthChecks();

var app = builder.Build();

// Outermost: the TraceId scope and request completion logging wrap everything below.
app.UseCorrelatedRequestLogging();
app.UseMiddleware<ExceptionMiddleware>();

// Authentication reads the token and sets the user; authorization then checks
// endpoint rules such as RequireAuthorization(). Both must run before the endpoints.
app.UseAuthentication();
app.UseAuthorization();

// Settings registered with ValidateOnStart (Jwt, EntraId, AuthenticationErrors) are
// otherwise checked only inside app.Run(), after the migration below. Checking them here
// first means invalid settings stop the app before it touches the database.
app.Services.GetRequiredService<IStartupValidator>().Validate();

// Apply database migrations at startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider
        .GetRequiredService<QuoteDbContext>();

    // ApplicationStopping is only signalled by StopApplication(). The host
    // wires Ctrl+C/SIGTERM to it inside app.Run(), which has not started yet,
    // so during this call Ctrl+C still ends the process the default way.
    await db.Database.MigrateAsync(app.Lifetime.ApplicationStopping);
}

await app.SeedDevelopmentUserAsync(app.Lifetime.ApplicationStopping);
await app.ProvisionTestAccountAsync(app.Lifetime.ApplicationStopping);

app.MapQuoteEndpoints();
app.MapCollectionEndpoints();
app.MapAuthEndpoints();
app.MapProfilingEndpoints();
app.MapReportEndpoints();

// Probes use GET (or HEAD); anything else is 405. Anonymous on purpose: an orchestrator has
// no token, and the response carries no data.
app.MapHealthChecks("/health")
    .AllowAnonymous()
    .WithMetadata(new HttpMethodMetadata(["GET", "HEAD"]));

app.Run();
