using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace KeyGate.Tests.Unit.Architecture;

// Project references are the compile-time boundary of the modular monolith. These tests
// read the .csproj files, so they also catch a reference that the compiler would drop
// from the assembly because no code uses it yet.
public class ProjectReferenceRulesTests
{
    public static TheoryData<string> ModuleProjects() => ToTheoryData(KeyGateSolution.Modules);

    public static TheoryData<string> AllProjects() =>
        ToTheoryData(KeyGateSolution.ProjectFiles().Select(KeyGateSolution.ProjectName));

    [Theory]
    [MemberData(nameof(ModuleProjects))]
    public void ModuleProject_ProjectReferences_AreOnlySharedKernel(string module)
    {
        var references = KeyGateSolution.ProjectReferences(ProjectFileOf(module));

        references.Should().BeEquivalentTo(
            [KeyGateSolution.SharedKernel],
            $"{module} may depend on the shared kernel only, never on another module");
    }

    [Fact]
    public void SharedKernelProject_ProjectReferences_AreEmpty()
    {
        var references = KeyGateSolution.ProjectReferences(ProjectFileOf(KeyGateSolution.SharedKernel));

        references.Should().BeEmpty("the shared kernel must not depend on any module");
    }

    [Theory]
    [MemberData(nameof(AllProjects))]
    public void KeyGateProject_ProjectReferences_NeverTargetQuotesApi(string project)
    {
        var references = KeyGateSolution.ProjectReferences(ProjectFileOf(project));

        references.Should().NotContain(
            reference => reference.Contains("QuotesApi", StringComparison.OrdinalIgnoreCase),
            $"{project} must stay independent of QuotesApi");
    }

    [Fact]
    public void KeyGateSolution_ProjectPaths_NeverIncludeQuotesApi()
    {
        var paths = XDocument.Load(Path.Combine(KeyGateSolution.Root, "KeyGate.slnx"))
            .Descendants("Project")
            .Select(project => (string?)project.Attribute("Path") ?? string.Empty)
            .ToList();

        paths.Should().NotBeEmpty();
        paths.Should().NotContain(
            path => path.Contains("QuotesApi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void QuotesApiSolutionAndProjects_NeverReferenceKeyGate()
    {
        var quotesFiles = Directory
            .EnumerateFiles(Path.Combine(KeyGateSolution.RepositoryRoot, "QuotesApi"), "*.csproj", SearchOption.AllDirectories)
            .Append(Path.Combine(KeyGateSolution.RepositoryRoot, "QuotesApi.slnx"))
            .ToList();

        quotesFiles.Should().NotBeEmpty();
        var offenders = quotesFiles
            .Where(file => File.ReadAllText(file).Contains("KeyGate", StringComparison.OrdinalIgnoreCase))
            .ToList();

        offenders.Should().BeEmpty("QuotesApi must stay independent of KeyGate");
    }

    private static string ProjectFileOf(string projectName) =>
        KeyGateSolution.ProjectFiles().Single(file => KeyGateSolution.ProjectName(file) == projectName);

    private static TheoryData<string> ToTheoryData(IEnumerable<string> values)
    {
        var data = new TheoryData<string>();
        foreach (var value in values)
        {
            data.Add(value);
        }

        return data;
    }
}
