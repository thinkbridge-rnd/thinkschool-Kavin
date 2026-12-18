using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Middleware;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilogLogging();
builder.Services.AddOpenTelemetryTracing(builder.Configuration);
builder.Services.AddAzureMonitorExport(builder.Configuration, builder.Environment);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration);

var app = builder.Build();

// Outermost: the TraceId scope and request completion logging wrap everything below.
app.UseCorrelatedRequestLogging();
app.UseMiddleware<ExceptionMiddleware>();

// Authentication reads the token and sets the user; authorization then checks
// endpoint rules such as RequireAuthorization(). Both must run before the endpoints.
app.UseAuthentication();
app.UseAuthorization();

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

app.MapQuoteEndpoints();
app.MapCollectionEndpoints();
app.MapAuthEndpoints();
app.MapProfilingEndpoints();

app.Run();
