using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;

namespace QueryProjectionExercise;

// Builds exercise contexts with SQL logging. Sensitive data logging (parameter values in the
// log) is enabled only when the caller names the "Development" environment explicitly: a
// missing or different name (including "development" in another case) keeps it off, so the
// safe behaviour is the default.
public static class ExerciseContextFactory
{
    public const string DevelopmentEnvironment = "Development";

    public static bool IsDevelopment(string? environmentName) =>
        string.Equals(environmentName, DevelopmentEnvironment, StringComparison.Ordinal);

    public static ExerciseDbContext Create(string databaseName, string? environmentName, SqlCapture? capture = null)
    {
        var builder = new DbContextOptionsBuilder<ExerciseDbContext>()
            .UseSqlServer(ExerciseDatabase.ConnectionStringFor(databaseName));

        // Only the "command executed" event: one log entry per executed SQL command.
        if (capture is not null)
            builder.LogTo(capture.Add, [RelationalEventId.CommandExecuted], LogLevel.Information, DbContextLoggerOptions.None);

        if (IsDevelopment(environmentName))
            builder.EnableSensitiveDataLogging();

        return new ExerciseDbContext(builder.Options);
    }

    // Reads the effective option back from the built context, so tests check the real
    // configuration and not just the condition used to set it.
    public static bool IsSensitiveDataLoggingEnabled(DbContext context) =>
        context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.IsSensitiveDataLoggingEnabled ?? false;
}
