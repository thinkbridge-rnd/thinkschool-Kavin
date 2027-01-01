using System.Xml.Linq;

namespace KeyGate.Tests.Unit.Architecture;

// Locates the KeyGate source tree from the test output folder so the architecture tests
// read the real project files. A missing file fails the test instead of skipping it.
internal static class KeyGateSolution
{
    public const string SharedKernel = "KeyGate.SharedKernel";

    public static readonly string[] Modules = ["KeyGate.Access", "KeyGate.Usage", "KeyGate.Notifications"];

    public static string Root { get; } = FindUpwards("KeyGate.slnx");

    // The repository root is the folder that holds QuotesApi.slnx.
    public static string RepositoryRoot { get; } = FindUpwards("QuotesApi.slnx");

    public static IReadOnlyList<string> ProjectFiles() =>
        Directory.EnumerateFiles(Root, "*.csproj", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

    public static string ProjectName(string projectFile) =>
        Path.GetFileNameWithoutExtension(projectFile);

    public static IReadOnlyList<string> ProjectReferences(string projectFile) =>
        XDocument.Load(projectFile)
            .Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include") ?? string.Empty)
            .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))
            .ToList();

    private static string FindUpwards(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, fileName)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find {fileName} above {AppContext.BaseDirectory}.");
    }
}
