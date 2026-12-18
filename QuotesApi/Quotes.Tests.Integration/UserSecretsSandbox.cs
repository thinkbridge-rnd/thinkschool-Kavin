using System.Text.Json;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace Quotes.Tests.Integration;

// A User Secrets store for one test, inside a new temporary folder that the test owns.
// APPDATA is pointed at that folder, so PathHelper and the host's AddUserSecrets resolve
// secrets.json there instead of in the developer's real store, which is never read,
// written or deleted. Dispose restores APPDATA and deletes only the folder created here.
// Changes a process environment variable: use only in ProcessEnvironmentCollection.
internal sealed class UserSecretsSandbox : IDisposable
{
    private readonly EnvironmentVariableScope _environment = new();

    public UserSecretsSandbox(string userSecretsId)
    {
        Root = Directory.CreateTempSubdirectory("Quotes.Tests.Integration-usersecrets-").FullName;
        try
        {
            // PathHelper reads APPDATA first on every platform.
            _environment.Set("APPDATA", Root);
            SecretsPath = PathHelper.GetSecretsPathFromSecretsId(userSecretsId);
            if (!SecretsPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The User Secrets path is outside the sandbox; nothing was written.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string Root { get; }
    public string SecretsPath { get; }

    // Non-secret test values only.
    public void Write(IReadOnlyDictionary<string, string> secrets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SecretsPath)!);
        File.WriteAllText(SecretsPath, JsonSerializer.Serialize(secrets));
    }

    public void Dispose()
    {
        _environment.Dispose();
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true); // created by this instance; nothing else is in it
    }
}
