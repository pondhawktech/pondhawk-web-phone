// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Content comparison for the collection members of public records.
/// </summary>
/// <remarks>
/// A positional record compares its members with <see cref="EqualityComparer{T}.Default"/>, which
/// for a dictionary or a list means reference equality. Two records holding identical content are
/// therefore unequal, silently — the type looks like a value and behaves like a reference. Any
/// record here that carries a collection compares it with these instead.
/// </remarks>
internal static class StructuralEquality
{
    /// <summary>Compares two lists by content, in order.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="left">The first list.</param>
    /// <param name="right">The second list.</param>
    /// <returns><see langword="true"/> when both hold equal elements in the same order.</returns>
    public static bool SequenceEquals<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (!EqualityComparer<T>.Default.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Hashes a list by content, in order.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The list.</param>
    /// <returns>A hash code derived from the contents.</returns>
    public static int SequenceHashCode<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var accumulator = new HashCode();
        accumulator.Add(items.Count);

        foreach (var item in items)
        {
            accumulator.Add(item);
        }

        return accumulator.ToHashCode();
    }

    /// <summary>Compares two dictionaries by content.</summary>
    /// <param name="left">The first dictionary.</param>
    /// <param name="right">The second dictionary.</param>
    /// <returns><see langword="true"/> when both hold the same keys and values.</returns>
    public static bool DictionaryEquals(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Hashes a dictionary by content, independently of order.</summary>
    /// <param name="dictionary">The dictionary.</param>
    /// <returns>A hash code derived from the contents.</returns>
    public static int DictionaryHashCode(IReadOnlyDictionary<string, string> dictionary)
    {
        // Order-independent, because a dictionary has none.
        var accumulator = dictionary.Count;

        foreach (var (key, value) in dictionary)
        {
            accumulator ^= HashCode.Combine(key, value);
        }

        return accumulator;
    }
}
