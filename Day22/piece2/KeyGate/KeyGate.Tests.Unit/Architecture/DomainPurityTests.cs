using FluentAssertions;
using Xunit;

namespace KeyGate.Tests.Unit.Architecture;

public class DomainPurityTests : IDisposable
{
    // Each test instance gets its own folder, so tests share no state.
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "keygate-domain-purity-" + Guid.NewGuid().ToString("N"));

    public DomainPurityTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string> ModuleNames()
    {
        var data = new TheoryData<string>();
        foreach (var module in KeyGateSolution.Modules)
        {
            data.Add(module);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void ModuleDomainFolder_SourceFiles_DoNotUseAspNetCoreOrEntityFramework(string module)
    {
        var domainDirectory = Path.Combine(KeyGateSolution.Root, module, "Domain");

        var violations = DomainPurityRule.FindViolations(domainDirectory);

        violations.Should().BeEmpty($"{module}/Domain must stay free of web and persistence frameworks");
    }

    // The next tests prove the rule itself works. Without them the module test above would
    // pass while the Domain folders are still empty, and could also pass if the rule were broken.

    [Theory]
    [InlineData("using Microsoft.EntityFrameworkCore;", "Microsoft.EntityFrameworkCore")]
    [InlineData("using Microsoft.AspNetCore.Http;", "Microsoft.AspNetCore")]
    public void FindViolations_FileUsingForbiddenNamespace_ReportsTheFileAndNamespace(string usingLine, string expectedNamespace)
    {
        File.WriteAllText(Path.Combine(_directory, "ApiClient.cs"), usingLine + "\npublic class ApiClient { }");

        var violations = DomainPurityRule.FindViolations(_directory);

        violations.Should().ContainSingle().Which.Should().Contain("ApiClient.cs").And.Contain(expectedNamespace);
    }

    [Fact]
    public void FindViolations_ViolationInNestedFolder_IsReported()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_directory, "Keys")).FullName;
        File.WriteAllText(Path.Combine(nested, "ApiKey.cs"), "var x = Microsoft.EntityFrameworkCore.EF.Functions;");

        var violations = DomainPurityRule.FindViolations(_directory);

        violations.Should().ContainSingle().Which.Should().Contain("ApiKey.cs");
    }

    [Fact]
    public void FindViolations_CleanDomainFile_ReturnsNoViolations()
    {
        File.WriteAllText(Path.Combine(_directory, "ApiKey.cs"), "using System;\npublic class ApiKey { }");

        DomainPurityRule.FindViolations(_directory).Should().BeEmpty();
    }

    [Fact]
    public void FindViolations_MissingDirectory_ReturnsNoViolations()
    {
        DomainPurityRule.FindViolations(Path.Combine(_directory, "does-not-exist")).Should().BeEmpty();
    }
}
