// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Reflection;
using System.Text.RegularExpressions;

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>
/// No SIP, SDP, RTP, reSIProcate, recon or native concept may appear in the public
/// application API.
/// </summary>
/// <remarks>
/// A naming check rather than a semantic one, which is what it should be. The abstraction leaks
/// first through vocabulary — someone adds a <c>SipHeaders</c> property because it was convenient
/// — and a name is the cheapest place to catch that.
/// </remarks>
public sealed partial class PublicApiPurityTests
{
    private static readonly string[] ForbiddenWords =
    [
        "Sip", "Sdp", "Rtp", "Srtp", "Resip", "Recon", "Dialog", "Refer", "Replaces",
        "Invite", "Registrar", "Codec", "PortSip", "Ozeki", "Native", "Grpc", "Protobuf",
    ];

    /// <summary>
    /// Names that belong in the public vocabulary. Each is here because the product
    /// deliberately exposes it, not because it was inconvenient to rename.
    /// </summary>
    private static readonly Dictionary<string, string> PublicApiExemptions = new(StringComparer.Ordinal)
    {
        // Capability flags, so an app can tell a user what the
        // phone supports.
        ["Tls"] = "capability flag",
        ["Srtp"] = "capability flag",
        ["Opus"] = "capability flag",

        // A normalized failure category. A user-facing runtime has
        // to be able to say that the thing underneath it crashed.
        ["NativeFault"] = "normalized failure category",
    };

    [Fact]
    public void Public_abstractions_use_no_telephony_implementation_vocabulary()
    {
        Offenders("Pondhawk.Phone", PublicApiExemptions).ShouldBeEmpty(
            "the public API must describe a business telephone, not the stack underneath it");
    }

    [Fact]
    public void An_app_sees_only_the_phone_and_its_call_rules()
    {
        // The coordinator, the providers, the simulation and the in-process client are how the phone works, not what
        // an app uses. An app sets the phone up with AddWebPhone, so none of them need be public.
        string[] callRules = ["CoordinatorOptions", "DoNotDisturbPolicy", "OperationDeadlines", "RecordingPolicy", "WrapUpPolicy"];

        typeof(IPhoneClient).Assembly.GetExportedTypes()
            .Where(type => type.Namespace != "Pondhawk.Phone" && !(type.Namespace == "Pondhawk.Phone.Core" && callRules.Contains(type.Name)))
            .Select(type => type.FullName)
            .ShouldBeEmpty();
    }

    [Fact]
    public void The_matcher_flags_a_real_leak_and_ignores_an_innocent_word()
    {
        // Guards the guard. "Reconnecting" must not trip on "Recon", and a genuine leak must trip.
        ContainsForbiddenWord("Reconnecting").ShouldBeFalse();
        ContainsForbiddenWord("Deliverability").ShouldBeFalse();
        ContainsForbiddenWord("SipHeaders").ShouldBeTrue();
        ContainsForbiddenWord("ReconConversation").ShouldBeTrue();
    }

    private static string[] Offenders(string layer, Dictionary<string, string> exemptions) =>
        [.. PublicMemberNames(layer)
            .Select(StripAccessorPrefix)
            .Where(name => !exemptions.ContainsKey(name))
            .Where(ContainsForbiddenWord)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    private static IEnumerable<string> PublicMemberNames(string layer)
    {
        foreach (var type in typeof(IPhoneClient).Assembly.GetExportedTypes().Where(type => type.Namespace == layer))
        {
            yield return type.Name;

            const BindingFlags flags =
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (var member in type.GetMembers(flags))
            {
                yield return member.Name;
            }
        }
    }

    private static string StripAccessorPrefix(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("set_", StringComparison.Ordinal)
            ? name[4..]
            : name;

    /// <summary>
    /// Splits an identifier into PascalCase words and compares whole words. Substring matching
    /// would flag "Reconnecting" for containing "Recon", which is how a useful rule turns into a
    /// rule people disable.
    /// </summary>
    private static bool ContainsForbiddenWord(string name)
    {
        var words = PascalCaseBoundary().Split(name);
        return words.Any(word => ForbiddenWords.Contains(word, StringComparer.Ordinal));
    }

    [GeneratedRegex(@"(?<!^)(?=[A-Z])")]
    private static partial Regex PascalCaseBoundary();
}
