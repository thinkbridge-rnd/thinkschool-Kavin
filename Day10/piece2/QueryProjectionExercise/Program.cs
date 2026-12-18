using System.Diagnostics;
using BenchmarkDotNet.Running;
using QueryProjectionExercise;

// Usage: dotnet run -c Release --project <this project> -- demo [--environment Development]
//        dotnet run -c Release --project <this project> -- bench [BenchmarkDotNet args]
var command = args.FirstOrDefault();
var rest = args.Skip(1).ToArray();

switch (command)
{
    case "demo":
        await RunDemoAsync(rest);
        break;
    case "bench":
        if (Debugger.IsAttached)
            throw new InvalidOperationException("Run the benchmark without a debugger.");
        Console.WriteLine($"Seeding {ExerciseDatabase.QuoteCount} quotes into {ExerciseDatabase.BenchmarkName} (not measured)...");
        await ExerciseDatabase.RecreateAndSeedAsync(ExerciseDatabase.BenchmarkName, ExerciseDatabase.QuoteCount);
        BenchmarkRunner.Run<QuoteBenchmarks>(null, rest);
        break;
    default:
        Console.WriteLine("Usage: demo [--environment <name>] | bench [BenchmarkDotNet arguments]");
        return 1;
}

return 0;

static async Task RunDemoAsync(string[] options)
{
    // Development must be chosen explicitly; the default is a non-development environment.
    var environmentIndex = Array.IndexOf(options, "--environment");
    var environmentName = environmentIndex >= 0 && environmentIndex + 1 < options.Length
        ? options[environmentIndex + 1]
        : "Production";

    const string demoDb = ExerciseDatabase.NamePrefix + "_Demo";
    await ExerciseDatabase.RecreateAndSeedAsync(demoDb, ExerciseDatabase.QuoteCount);
    try
    {
        Console.WriteLine(await Demonstrations.RunAllAsync(demoDb, environmentName));
    }
    finally
    {
        await ExerciseDatabase.DropAsync(demoDb);
    }
}
