namespace KeyGate.Tests.Unit.Architecture;

// Domain code must not depend on the web framework or the persistence framework.
// This is a source scan, not a reflection check, so it also sees dependencies used only
// inside a method body. It flags any mention, comments included: a domain file has no
// reason to name these namespaces.
internal static class DomainPurityRule
{
    public static readonly string[] ForbiddenNamespaces =
    [
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
    ];

    // A module that has no Domain folder yet has nothing to violate.
    public static IReadOnlyList<string> FindViolations(string domainDirectory)
    {
        if (!Directory.Exists(domainDirectory))
        {
            return [];
        }

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(domainDirectory, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (var forbidden in ForbiddenNamespaces.Where(ns => text.Contains(ns, StringComparison.Ordinal)))
            {
                violations.Add($"{Path.GetRelativePath(domainDirectory, file)} uses {forbidden}");
            }
        }

        return violations;
    }
}
