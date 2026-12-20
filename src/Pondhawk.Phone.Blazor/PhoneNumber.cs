// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Blazor;

/// <summary>Turns a phone number as people write it into one a PBX can dial, and back.</summary>
public static class PhoneNumber
{
    /// <summary>
    /// Removes the punctuation from a number, so <c>+1 (813) 555-0100</c> becomes <c>18135550100</c>.
    /// </summary>
    /// <remarks>
    /// The <c>+</c> goes only from a North American number, because the PBX dials those as 10 or 11
    /// digits. Anything after a letter is dropped, so an extension ("x 12") is not dialled as part
    /// of the number. A SIP address is left alone.
    /// </remarks>
    /// <param name="text">The number as written.</param>
    /// <returns>What to dial. Empty when there is nothing to dial.</returns>
    public static string ToDial(string? text)
    {
        var number = (text ?? string.Empty).Trim();

        if (number.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            number = number[4..].Split(';')[0];
        }

        if (number.Contains('@', StringComparison.Ordinal) ||
            number.StartsWith("sip:", StringComparison.OrdinalIgnoreCase))
        {
            return number;
        }

        var dialled = string.Concat(number
            .TakeWhile(c => !char.IsLetter(c))
            .Where((c, index) => char.IsAsciiDigit(c) || c is '*' or '#' || (c == '+' && index == 0)));

        return dialled is ['+', '1', ..] && dialled.Length == 12 ? dialled[1..]
            : dialled == "+" ? string.Empty
            : dialled;
    }

    /// <summary>Writes a North American number the way people read it, and any other unchanged.</summary>
    /// <param name="number">The number as the network gave it.</param>
    /// <returns>The number to show.</returns>
    public static string ToDisplay(string number)
    {
        ArgumentNullException.ThrowIfNull(number);

        var digits = number.StartsWith('+') ? number[1..] : number;

        if (digits.Length == 11 && digits[0] == '1')
        {
            digits = digits[1..];
        }

        return digits.Length == 10 && digits.All(char.IsAsciiDigit)
            ? $"({digits[..3]}) {digits[3..6]}-{digits[6..]}"
            : number;
    }
}
