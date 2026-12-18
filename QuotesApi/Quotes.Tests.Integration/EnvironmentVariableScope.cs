namespace Quotes.Tests.Integration;

// Sets process environment variables for one test and, on Dispose, puts each back exactly
// as it was: its previous value, or unset if it did not exist. Values are never logged.
// Environment variables are process-wide: use only in ProcessEnvironmentCollection.
internal sealed class EnvironmentVariableScope : IDisposable
{
    private readonly Dictionary<string, string?> _original = new(StringComparer.OrdinalIgnoreCase);

    public void Set(string name, string? value)
    {
        // Only the first call records the original state, so setting a variable twice
        // still restores the value from before the scope.
        _original.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _original)
            Environment.SetEnvironmentVariable(name, value);
        _original.Clear();
    }
}
