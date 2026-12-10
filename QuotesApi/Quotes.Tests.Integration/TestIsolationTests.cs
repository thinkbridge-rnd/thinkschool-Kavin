using System.Reflection;
using Microsoft.Extensions.Configuration.UserSecrets;
using Xunit;

namespace Quotes.Tests.Integration;

// The cleanup helpers that configuration tests rely on must restore the machine exactly
// and must never delete data they did not create. Values are compared, never printed.
[Collection(nameof(ProcessEnvironmentCollection))]
public sealed class TestIsolationTests
{
    // Names no other code uses.
    private const string Probe = "QuotesApiTests__IsolationProbe";
    private const string SecondProbe = "QuotesApiTests__IsolationProbe2";

    [Fact]
    public void EnvironmentVariableScope_PreExistingVariable_IsRestoredToItsOriginalValue()
    {
        // Arrange
        Environment.SetEnvironmentVariable(Probe, "original");
        try
        {
            // Act
            using (var scope = new EnvironmentVariableScope())
            {
                scope.Set(Probe, "first");
                scope.Set(Probe, "second"); // the first call's original is what is restored
                Assert.Equal("second", Environment.GetEnvironmentVariable(Probe));
            }

            // Assert
            Assert.Equal("original", Environment.GetEnvironmentVariable(Probe));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Probe, null);
        }
    }

    [Fact]
    public void EnvironmentVariableScope_InitiallyAbsentVariable_IsAbsentAgainAfterDispose()
    {
        // Arrange
        Assert.Null(Environment.GetEnvironmentVariable(SecondProbe));

        // Act
        using (var scope = new EnvironmentVariableScope())
            scope.Set(SecondProbe, "temporary");

        // Assert: unset, not an empty string
        Assert.Null(Environment.GetEnvironmentVariable(SecondProbe));
        Assert.False(Environment.GetEnvironmentVariables().Contains(SecondProbe));
    }

    [Fact]
    public void EnvironmentVariableScope_PreExistingVariableUnsetInTheScope_IsRestored()
    {
        // Arrange
        Environment.SetEnvironmentVariable(Probe, "original");
        try
        {
            // Act
            using (var scope = new EnvironmentVariableScope())
            {
                scope.Set(Probe, null);
                Assert.Null(Environment.GetEnvironmentVariable(Probe));
            }

            // Assert
            Assert.Equal("original", Environment.GetEnvironmentVariable(Probe));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Probe, null);
        }
    }

    [Fact]
    public void EnvironmentVariableScope_OperationThrows_StillRestoresTheVariable()
    {
        // Arrange
        Environment.SetEnvironmentVariable(Probe, "original");
        try
        {
            // Act
            var thrown = Assert.Throws<InvalidOperationException>((Action)(() =>
            {
                using var scope = new EnvironmentVariableScope();
                scope.Set(Probe, "changed");
                throw new InvalidOperationException("simulated test failure");
            }));

            // Assert
            Assert.Equal("simulated test failure", thrown.Message);
            Assert.Equal("original", Environment.GetEnvironmentVariable(Probe));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Probe, null);
        }
    }

    [Fact]
    public void UserSecretsSandbox_ResolvesSecretsInsideItsOwnTemporaryRoot_NotTheRealStore()
    {
        // Arrange
        var realPath = PathHelper.GetSecretsPathFromSecretsId(ConfigurationPrecedenceTests.TestUserSecretsId);

        // Act
        using var sandbox = new UserSecretsSandbox(ConfigurationPrecedenceTests.TestUserSecretsId);

        // Assert
        Assert.StartsWith(sandbox.Root + Path.DirectorySeparatorChar, sandbox.SecretsPath);
        Assert.NotEqual(realPath, sandbox.SecretsPath);
        Assert.Equal(sandbox.SecretsPath,
            PathHelper.GetSecretsPathFromSecretsId(ConfigurationPrecedenceTests.TestUserSecretsId));
    }

    [Fact]
    public void UserSecretsSandbox_Dispose_DeletesOnlyItsRootAndLeavesOtherDataAndTheApiSecretsUntouched()
    {
        // Arrange: unrelated data next to the sandbox, and the API's real User Secrets file
        // (compared by existence and timestamp only; its content is never read)
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        var unrelated = Directory.CreateTempSubdirectory("Quotes.Tests.Integration-unrelated-").FullName;
        var unrelatedFile = Path.Combine(unrelated, "secrets.json");
        File.WriteAllText(unrelatedFile, "{}");
        var apiSecrets = PathHelper.GetSecretsPathFromSecretsId(
            typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId);
        var apiSecretsBefore = FileState(apiSecrets);
        try
        {
            // Act
            string root;
            using (var sandbox = new UserSecretsSandbox(ConfigurationPrecedenceTests.TestUserSecretsId))
            {
                sandbox.Write(new Dictionary<string, string> { ["Jwt:Issuer"] = "sandbox" });
                root = sandbox.Root;
            }

            // Assert
            Assert.False(Directory.Exists(root));
            Assert.True(File.Exists(unrelatedFile));
            Assert.Equal(originalAppData, Environment.GetEnvironmentVariable("APPDATA"));
            Assert.Equal(apiSecretsBefore, FileState(apiSecrets));
        }
        finally
        {
            Directory.Delete(unrelated, recursive: true); // created by this test
        }
    }

    [Fact]
    public void UserSecretsSandbox_OperationThrows_StillDeletesItsRootAndRestoresAppData()
    {
        // Arrange
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        string? root = null;

        // Act
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var sandbox = new UserSecretsSandbox(ConfigurationPrecedenceTests.TestUserSecretsId);
            root = sandbox.Root;
            sandbox.Write(new Dictionary<string, string> { ["Jwt:Issuer"] = "sandbox" });
            throw new InvalidOperationException("simulated test failure");
        }));

        // Assert
        Assert.NotNull(root);
        Assert.False(Directory.Exists(root));
        Assert.Equal(originalAppData, Environment.GetEnvironmentVariable("APPDATA"));
    }

    [Fact]
    public void ConfigurationPrecedenceTests_SandboxCreationFails_RemovesTheContentRootItCreated()
    {
        // Arrange: the collection is not parallel, so no other test creates these folders now
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        var before = ConfigurationContentRoots();
        string[] createdBeforeFailure = [];

        // Act
        var thrown = Assert.Throws<InvalidOperationException>(() => new ConfigurationPrecedenceTests(() =>
        {
            createdBeforeFailure = ConfigurationContentRoots().Except(before).ToArray();
            throw new InvalidOperationException("simulated sandbox failure");
        }));

        // Assert: the folder existed when the sandbox failed, and is gone afterwards
        Assert.Equal("simulated sandbox failure", thrown.Message);
        Assert.Single(createdBeforeFailure);
        Assert.False(Directory.Exists(createdBeforeFailure[0]));
        Assert.Equal(before, ConfigurationContentRoots());
        Assert.Equal(originalAppData, Environment.GetEnvironmentVariable("APPDATA"));
    }

    private static string[] ConfigurationContentRoots() =>
        Directory.GetDirectories(Path.GetTempPath(), "Quotes.Tests.Integration-config-*").Order().ToArray();

    private static (bool Exists, DateTime LastWriteUtc) FileState(string path) =>
        File.Exists(path) ? (true, File.GetLastWriteTimeUtc(path)) : (false, default);
}
