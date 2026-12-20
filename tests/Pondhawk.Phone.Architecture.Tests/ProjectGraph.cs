// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Xml.Linq;

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>
/// Reads the repository's project files so dependency rules can be asserted against what is
/// declared, not against what a compiler happened to emit.
/// </summary>
/// <remarks>
/// Deliberately not based on <c>Assembly.GetReferencedAssemblies</c>. That reports only the
/// assemblies a compiled module actually touches, so a project that declares a forbidden reference
/// but has not used it yet would pass. A forbidden reference is a violation the moment it is
/// declared.
/// </remarks>
internal static class ProjectGraph
{
    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> Graph = new(Build);

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> Packages = new(BuildPackages);

    /// <summary>Every owned project, mapped to the projects it references directly.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> DirectReferences => Graph.Value;

    /// <summary>Every owned project, mapped to the NuGet packages it references directly.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> PackageReferences => Packages.Value;

    /// <summary>The names of every project under <c>src</c>.</summary>
    public static IReadOnlyList<string> RuntimeProjects =>
        [.. Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot().FullName, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .Select(name => name!)
            .Order(StringComparer.Ordinal)];

    /// <summary>Returns the projects a project references, directly or transitively.</summary>
    /// <param name="projectName">The project to start from.</param>
    /// <returns>Every project reachable from it.</returns>
    public static IReadOnlySet<string> TransitiveReferences(string projectName)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(projectName);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!DirectReferences.TryGetValue(current, out var references))
            {
                continue;
            }

            foreach (var reference in references)
            {
                if (seen.Add(reference))
                {
                    pending.Push(reference);
                }
            }
        }

        return seen;
    }

    /// <summary>Locates the repository root by walking up to the solution file.</summary>
    /// <returns>The repository root directory.</returns>
    public static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !directory.EnumerateFiles("*.slnx").Any())
        {
            directory = directory.Parent;
        }

        return directory
            ?? throw new InvalidOperationException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    private static Dictionary<string, IReadOnlyList<string>> Build()
    {
        var root = RepositoryRoot();
        var graph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var directory in new[] { "src", "tests" })
        {
            var path = Path.Combine(root.FullName, directory);
            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (var projectFile in Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(projectFile);
                graph[name] = ReadProjectReferences(projectFile);
            }
        }

        return graph;
    }

    private static Dictionary<string, IReadOnlyList<string>> BuildPackages()
    {
        var root = RepositoryRoot();
        var packages = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var directory in new[] { "src", "tests" })
        {
            var path = Path.Combine(root.FullName, directory);
            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (var projectFile in Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories))
            {
                packages[Path.GetFileNameWithoutExtension(projectFile)] =
                    [.. XDocument.Load(projectFile)
                        .Descendants("PackageReference")
                        .Select(element => element.Attribute("Include")?.Value)
                        .Where(include => !string.IsNullOrWhiteSpace(include))
                        .Select(include => include!)
                        .Order(StringComparer.Ordinal)];
            }
        }

        return packages;
    }

    private static IReadOnlyList<string> ReadProjectReferences(string projectFile)
    {
        var document = XDocument.Load(projectFile);

        return [.. document
            .Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => Path.GetFileNameWithoutExtension(include!.Replace('\\', '/')))
            .Order(StringComparer.Ordinal)];
    }
}
