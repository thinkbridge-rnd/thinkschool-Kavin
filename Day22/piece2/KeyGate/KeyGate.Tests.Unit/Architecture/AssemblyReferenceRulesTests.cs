using System.Reflection;
using FluentAssertions;
using Xunit;

namespace KeyGate.Tests.Unit.Architecture;

// The compiled assemblies are the second line of defence: the compiler records a reference
// only when code actually uses it, so this catches real coupling that slipped in (for
// example through a transitive type) while ProjectReferenceRulesTests catches declared ones.
public class AssemblyReferenceRulesTests
{
    public static TheoryData<string> ModuleAssemblies()
    {
        var data = new TheoryData<string>();
        foreach (var module in KeyGateSolution.Modules)
        {
            data.Add(module);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModuleAssemblies))]
    public void ModuleAssembly_ReferencedAssemblies_ExcludeOtherModules(string module)
    {
        var referenced = ReferencedAssemblyNames(module);
        var otherModules = KeyGateSolution.Modules.Where(other => other != module);

        referenced.Should().NotIntersectWith(otherModules, $"{module} must not use another module");
    }

    [Theory]
    [MemberData(nameof(ModuleAssemblies))]
    public void ModuleAssembly_ReferencedAssemblies_ExcludeQuotesApi(string module)
    {
        ReferencedAssemblyNames(module).Should().NotContain(
            name => name.StartsWith("QuotesApi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SharedKernelAssembly_ReferencedAssemblies_ExcludeModulesAndQuotesApi()
    {
        var referenced = ReferencedAssemblyNames(KeyGateSolution.SharedKernel);

        referenced.Should().NotIntersectWith(KeyGateSolution.Modules);
        referenced.Should().NotContain(
            name => name.StartsWith("QuotesApi", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> ReferencedAssemblyNames(string assemblyName) =>
        Assembly.Load(assemblyName)
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToList();
}
