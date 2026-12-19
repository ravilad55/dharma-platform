using System.Text.RegularExpressions;

namespace Dharma.SharedKernel.Abstractions;

/// <summary>
/// The one rule for text that is kept for good and must carry no contact details: explanations of shop deactivations, inventory notes and
/// the notes of order cancellations.
/// </summary>
public static partial class ContactDetails
{
    /// <summary>Contact phone numbers have at least this many digits.</summary>
    public const int PhoneLikeDigitCount = 7;

    /// <summary>Whether the text has control characters other than line breaks and tabs.</summary>
    public static bool HasForbiddenControlCharacters(string text) =>
        text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));

    /// <summary>Whether free text may hold a phone number or an email address.</summary>
    public static bool AreIn(string text) => ContainsPhoneLikeNumber(text) || EmailLike().IsMatch(text);

    /// <summary>
    /// <see cref="PhoneLikeDigitCount"/> or more digits (any script) in a row, ignoring the
    /// separators phone numbers are written with: spaces, hyphens, brackets and plus signs.
    /// <para>
    /// A calendar date written with hyphens (<c>2027-01-15</c>, <c>15-01-2027</c> or <c>01-15-2027</c>:
    /// a year from 1900 to 2099, a month from 1 to 12 and a day from 1 to 31, in digits of any script)
    /// adds no digits. It does not end a run either, so digits written on both sides of a date still
    /// count together, and a phone number cannot hide behind one.
    /// </para>
    /// </summary>
    private static bool ContainsPhoneLikeNumber(string text)
    {
        // Digits of every script as ASCII, one character for one, so that dates are recognised whatever
        // digits they are written in; then each date is blanked out with spaces, which the count below
        // treats as a separator.
        var characters = text.Select(character => char.IsDigit(character) ? (char)('0' + (int)char.GetNumericValue(character)) : character).ToArray();
        foreach (Match date in HyphenatedDate().Matches(new string(characters)))
            characters.AsSpan(date.Index, date.Length).Fill(' ');

        var digits = 0;
        foreach (var character in characters)
        {
            if (char.IsDigit(character))
            {
                if (++digits >= PhoneLikeDigitCount) return true;
            }
            else if (character is not (' ' or ' ' or '-' or '(' or ')' or '+'))
            {
                digits = 0;
            }
        }
        return false;
    }

    [GeneratedRegex(@"[^\s@]@[^\s@]+\.[^\s@]")]
    private static partial Regex EmailLike();

    // A whole calendar date with hyphens, in ASCII digits: year-month-day, day-month-year or
    // month-day-year. Not part of a longer number: no digit directly before or after it.
    [GeneratedRegex(@"(?<![0-9])(?:(?:19|20)[0-9]{2}-(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])|(?:0?[1-9]|[12][0-9]|3[01])-(?:0?[1-9]|1[0-2])-(?:19|20)[0-9]{2}|(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])-(?:19|20)[0-9]{2})(?![0-9])")]
    private static partial Regex HyphenatedDate();
}
