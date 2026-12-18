using System.Globalization;
using System.Text;

namespace InfernoCloud.Service;

/// <summary>The form of an address mail is sent to or from.</summary>
public static class MailAddresses
{
    /// <summary>The longest address there is (RFC 5321: a path of 256 octets, less its brackets).</summary>
    public const int Length = 254;

    /// <summary>
    /// An address as an account keeps it, or null when it is not one: plain (<see cref="IsPlain"/>,
    /// so ASCII), then lower-cased. make-team holds the owner's address to this before it stores
    /// it in the invitation, enrolling copies the invitation's into the account, and the database
    /// holds both to their lower case (a check) and an account's to one account an address (a
    /// unique key on it as kept); so an address typed in any case finds the one account it names.
    /// </summary>
    public static string? AsKept(string given) => IsPlain(given) ? given.ToLowerInvariant() : null;

    /// <summary>
    /// A plain address, as it may stand alone in a header with nothing to quote or escape: at most
    /// <see cref="Length"/> characters; a local part of 1 to 64 ASCII letters, digits and
    /// <c>. _ + -</c>, with no dot at either end and no two together; one <c>@</c>; a domain of at
    /// least two labels of 1 to 63 ASCII letters, digits and hyphens, no hyphen at either end of a
    /// label. Narrower than RFC 5322 on purpose: no comma, angle bracket, quote, parenthesis,
    /// space, control character or anything beyond ASCII can be in one.
    /// </summary>
    public static bool IsPlain(string address)
    {
        if (address.Length > Length)
        {
            return false;
        }

        var at = address.IndexOf('@', StringComparison.Ordinal);
        if (at is < 1 or > 64 || address.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var local = address[..at];
        if (!local.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-') || local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = address[(at + 1)..].Split('.');
        return labels.Length >= 2
            && labels.All(label =>
                label.Length is >= 1 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && label[0] != '-' && label[^1] != '-'
            );
    }
}

/// <summary>What a team or the operator wrote, held to what may go into a message's text.</summary>
public static class MailText
{
    /// <summary>
    /// Why <paramref name="value"/> may not go into a message, or null when it may; never the value.
    /// Refused: empty or only white space; a control character (a line end, a tab and NUL among
    /// them); a line or paragraph separator; a character that turns the direction of the text
    /// around it (the bidirectional embeddings, overrides and isolates, U+202A to U+202E and
    /// U+2066 to U+2069); half of a surrogate pair. Refused, not cleaned: a name is shown to the
    /// person as written or not at all.
    /// </summary>
    public static string? Refusal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "is empty";
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                return "holds half of a surrogate pair";
            }

            if (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return "holds a control character or a line break";
            }

            if (c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
            {
                return "holds a character that turns the direction of the text";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <paramref name="name"/> could be read by a mail program as an address or a link, or
    /// null when it could not; never the value. Refused: an @; "://"; and a full stop (the ASCII
    /// one, or one that browsers take for it: U+3002, U+FF0E and U+FF61) that follows a letter or a
    /// digit and is followed by two or more letters, as a host name has. A mail program makes a
    /// link of a host name or a scheme, and so a name would carry a stranger's link in our mail.
    /// The name is read with every format character (Unicode category Cf: a soft hyphen, a zero
    /// width space or joiner, U+2060, U+FEFF) left out, as a browser reads a host name, and its
    /// letters and digits by code point, so that mathematical letters count as letters. A name that
    /// holds such a character and looks like no link passes: some scripts need the joiners.
    /// "J.R. Smith", "Team 2.0", "Racing: Blue" and "Team A/B" pass; so does a bare IP address,
    /// which some mail programs make a link of.
    /// </summary>
    public static string? LinkRefusal(string name)
    {
        var runes = name.EnumerateRunes().Where(each => Rune.GetUnicodeCategory(each) != UnicodeCategory.Format).ToArray();
        var plain = string.Concat(runes.Select(each => each.ToString()));
        if (plain.Contains('@', StringComparison.Ordinal))
        {
            return "holds an @, as an address has";
        }

        if (plain.Contains("://", StringComparison.Ordinal))
        {
            return "holds ://, as a link has";
        }

        for (var i = 1; i + 2 < runes.Length; i++)
        {
            if (
                runes[i].Value is 0x2E or 0x3002 or 0xFF0E or 0xFF61
                && Rune.IsLetterOrDigit(runes[i - 1])
                && Rune.IsLetter(runes[i + 1])
                && Rune.IsLetter(runes[i + 2])
            )
            {
                return "holds a full stop between a letter or a digit and two letters, as a web address has";
            }
        }

        return null;
    }

    /// <summary>The longest name a team or a person is given by the operator.</summary>
    public const int NameLength = 100;

    /// <summary>
    /// Why a name the operator gives (a team's, its owner's, a support person's) is refused, or null
    /// when it is not; never the value: its own limits, then what keeps it out of a message's text
    /// (<see cref="Refusal"/>) and from being read as an address or a link (<see cref="LinkRefusal"/>).
    /// The sign-in service's commands and the master tool hold a name to this one rule.
    /// </summary>
    public static string? NameRefusal(string name) =>
        name.Length == 0 || string.IsNullOrWhiteSpace(name) ? "is empty"
        : name.Length > NameLength ? $"is longer than {NameLength} characters"
        : name.Trim().Length != name.Length ? "begins or ends with a space"
        : name.Any(char.IsControl) ? "holds a control character"
        : Refusal(name) ?? LinkRefusal(name);
}
