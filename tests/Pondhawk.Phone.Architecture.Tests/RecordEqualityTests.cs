// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>
/// A record that carries a collection does not have value semantics unless it says so.
/// </summary>
/// <remarks>
/// <para>
/// A positional record compares its members with <see cref="EqualityComparer{T}.Default"/>, which
/// for a list or a dictionary means reference equality. Two records holding identical content are
/// therefore unequal — silently. The type looks like a value and behaves like a reference, and the
/// symptom appears far from the cause.
/// </para>
/// <para>
/// This has already caught three types the hard way: a failure, an audio device and a scenario, in
/// each case as a confusing test result rather than as a compiler error. This test exists so there
/// is no fourth.
/// </para>
/// </remarks>
public sealed class RecordEqualityTests
{
    /// <summary>
    /// Whole families deliberately left with reference equality, with the reason.
    /// </summary>
    /// <remarks>
    /// By base type rather than by name, because "an event is identified by its position in the
    /// journal, not by its contents" is one rule — and listing every subclass would mean the next
    /// event added silently escapes the guard.
    /// </remarks>
    private static readonly (Type Base, string Reason)[] AcceptedFamilies =
    [
        (typeof(PhoneEvent), "an event is identified by its journal position, not its contents"),
        (typeof(Providers.ProviderEvent), "an event is identified by its sequence, not its contents"),
        (typeof(PhoneActivity), "an event is something that happened once, not a value to compare"),
    ];

    public static TheoryData<Type> PublicRecordsCarryingCollections()
    {
        var data = new TheoryData<Type>();

        foreach (var assembly in OwnedAssemblies())
        {
            foreach (var type in assembly.GetExportedTypes())
            {
                if (IsRecord(type) && CollectionMembers(type).Count > 0)
                {
                    data.Add(type);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PublicRecordsCarryingCollections))]
    public void A_record_carrying_a_collection_compares_by_content_or_is_a_recorded_exception(Type type)
    {
        if (AcceptedFamilies.Any(family => family.Base.IsAssignableFrom(type)))
        {
            return;
        }

        // The compiler generates Equals(T) on every record, so its presence proves nothing. What
        // matters is whether a person wrote one — and a hand-written method carries no
        // [CompilerGenerated].
        var declaresEquals = type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Any(method =>
                method.Name == nameof(Equals) &&
                method.GetParameters() is [{ } parameter] &&
                parameter.ParameterType == type &&
                !method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false));

        var members = string.Join(", ", CollectionMembers(type).Select(property => property.Name));

        declaresEquals.ShouldBeTrue(
            $"{type.Name} carries a collection ({members}) and so compares by reference unless it " +
            "declares its own Equals. Use StructuralEquality, or add it to the accepted list with " +
            "a reason.");
    }

    [Fact]
    public void The_guard_can_actually_fail()
    {
        // The compiler generates Equals(T) on every record, so an earlier version of this test
        // matched the generated one and passed for everything — a guard that proves nothing is
        // worse than no guard. This pins the distinction it now relies on.
        var generated = typeof(RemoteParty)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(method =>
                method.Name == nameof(Equals) &&
                method.GetParameters() is [{ } parameter] &&
                parameter.ParameterType == typeof(RemoteParty));

        generated.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false).ShouldBeTrue();

        var handWritten = typeof(PhoneFailure)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(method =>
                method.Name == nameof(Equals) &&
                method.GetParameters() is [{ } parameter] &&
                parameter.ParameterType == typeof(PhoneFailure));

        handWritten.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false).ShouldBeFalse();
    }

    private static IReadOnlyList<Assembly> OwnedAssemblies() => [typeof(IPhoneClient).Assembly];

    private static bool IsRecord(Type type) =>
        type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is not null;

    private static IReadOnlyList<PropertyInfo> CollectionMembers(Type type) =>
        [.. type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property =>
                property.PropertyType != typeof(string) &&
                typeof(IEnumerable).IsAssignableFrom(property.PropertyType))];
}
