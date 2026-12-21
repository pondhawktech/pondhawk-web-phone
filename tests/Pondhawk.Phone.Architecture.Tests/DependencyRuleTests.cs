// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Text.RegularExpressions;

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>
/// What may use what. The user interface must work with any phone, and the browser's calls must
/// work with any user interface, so neither may know the other.
/// </summary>
public sealed partial class DependencyRuleTests
{
    private const string Phone = "Pondhawk.Phone";

    [Fact]
    public void There_are_three_packages()
    {
        ProjectGraph.RuntimeProjects.ShouldBe([Phone, "Pondhawk.Phone.Blazor", "Pondhawk.Phone.Provisioning"], ignoreOrder: true);
    }

    [Fact]
    public void The_server_side_shares_only_the_wire_format_with_the_phone()
    {
        ProjectGraph.DirectReferences["Pondhawk.Phone.Provisioning"].ShouldBeEmpty();
    }

    [Fact]
    public void The_phone_references_no_other_package_of_ours()
    {
        ProjectGraph.DirectReferences[Phone].ShouldBeEmpty();
    }

    [Fact]
    public void The_user_interface_references_only_the_phone()
    {
        ProjectGraph.DirectReferences["Pondhawk.Phone.Blazor"].ShouldBe([Phone]);
    }

    // Inside a package the compiler allows everything, so the layers are checked in the source.
    [Theory]
    [InlineData("Pondhawk.Phone/*.cs", "")]                            // The public API stands alone.
    [InlineData("Pondhawk.Phone/Providers", "")]                       // What a provider must do.
    [InlineData("Pondhawk.Phone/Core", "Providers")]                   // The call rules know no real provider.
    [InlineData("Pondhawk.Phone/InProcess", "Core,Providers")]
    [InlineData("Pondhawk.Phone/Simulation", "Providers")]             // A provider has no call rules.
    [InlineData("Pondhawk.Phone/WebRtc", "Providers")]                 // Nor does this one.
    [InlineData("Pondhawk.Phone/Hosting", "Core,InProcess,Providers,Simulation,WebRtc")] // Puts the phone together.
    [InlineData("Pondhawk.Phone.Blazor", "")]                          // Works with any IPhoneClient.
    [InlineData("Pondhawk.Phone.Provisioning", "")]
    public void A_layer_uses_only_the_public_api_and_the_layers_it_may(string layer, string allowed)
    {
        var offenders = Sources(layer)
            .SelectMany(file => LayerName().Matches(WithoutComments(File.ReadAllText(file)))
                .Select(match => match.Groups[1].Value)
                .Where(used => !allowed.Split(',').Contains(used, StringComparer.Ordinal) && !layer.EndsWith(used, StringComparison.Ordinal))
                .Select(used => $"{Path.GetFileName(file)} uses {used}"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        offenders.ShouldBeEmpty();
    }

    private static string[] Sources(string layer)
    {
        var source = Path.Combine(ProjectGraph.RepositoryRoot().FullName, "src");
        var files = layer.EndsWith("/*.cs", StringComparison.Ordinal)
            ? Directory.EnumerateFiles(Path.Combine(source, layer[..^5]), "*.cs")
            : Directory.EnumerateFiles(Path.Combine(source, layer), "*", SearchOption.AllDirectories)
                .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal));
        var separator = Path.DirectorySeparatorChar;
        string[] found = [.. files.Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))];
        found.ShouldNotBeEmpty();
        return found;
    }

    private static string WithoutComments(string source) => Comment().Replace(source, "");

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex Comment();

    // A using, or a partly qualified name: "Providers.ProviderEvent".
    [GeneratedRegex(@"(?:Pondhawk\.Phone\.|(?<![\w.""]))(Providers|Core|InProcess|Simulation|WebRtc|Hosting|Blazor)(?=[.;])")]
    private static partial Regex LayerName();
}
