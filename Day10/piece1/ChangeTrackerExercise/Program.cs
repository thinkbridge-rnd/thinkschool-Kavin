using System.Diagnostics;
using BenchmarkDotNet.Running;
using ChangeTrackerExercise;

// Usage: dotnet run -c Release --project <this project> -- demo|bench [BenchmarkDotNet args]
var command = args.FirstOrDefault();
var rest = args.Skip(1).ToArray();

switch (command)
{
    case "demo":
        await RunDemoAsync();
        break;
    case "bench":
        if (Debugger.IsAttached)
            throw new InvalidOperationException("Run the benchmark without a debugger.");
        Console.WriteLine($"Seeding {ExerciseDatabase.BenchmarkQuoteCount} quotes into {ExerciseDatabase.BenchmarkName} (not measured)...");
        await ExerciseDatabase.RecreateAndSeedAsync(ExerciseDatabase.BenchmarkName, ExerciseDatabase.BenchmarkQuoteCount);
        BenchmarkRunner.Run<QuoteBenchmarks>(null, rest);
        break;
    default:
        Console.WriteLine("Usage: demo | bench [BenchmarkDotNet arguments]");
        return 1;
}

return 0;

static async Task RunDemoAsync()
{
    const string demoDb = ExerciseDatabase.NamePrefix + "_Demo";
    await ExerciseDatabase.RecreateAndSeedAsync(demoDb, 10);
    try
    {
        Console.WriteLine("== Entity states ==");
        Console.WriteLine(await Demonstrations.EntityStatesAsync(demoDb));
        Console.WriteLine("== Identity resolution ==");
        Console.WriteLine(await Demonstrations.IdentityResolutionAsync(demoDb));
        Console.WriteLine("== Persistence ==");
        Console.WriteLine(await Demonstrations.PersistenceAsync(demoDb));
    }
    finally
    {
        await ExerciseDatabase.DropAsync(demoDb);
    }
}
