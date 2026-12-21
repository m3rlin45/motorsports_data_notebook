using System.Globalization;
using System.Text;

namespace InfernoCloud.Service;

public static class MailAddresses
{
    public const int Length = 254;

    public static string? AsKept(string given) => IsPlain(given) ? given.ToLowerInvariant() : null;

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

public static class MailText
{
    // Why `value` may not go into a message, or null when it may; never the value. Refused: empty or only white
    // space; a control character (a line end, a tab and NUL among them); a line or paragraph separator; a
    // character that turns the direction of the text around it (the bidirectional embeddings, overrides and
    // isolates, U+202A to U+202E and U+2066 to U+2069); half of a surrogate pair. Refused, not cleaned: a name is
    // shown to the person as written or not at all.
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

    public const int NameLength = 100;

    // Why a name the operator gives (a team's, its owner's, a support person's) is refused, or null when it is
    // not; never the value: its own limits, then what keeps it out of a message's text (`Refusal`) and from being
    // read as an address or a link (`LinkRefusal`). The sign-in service's commands and the master tool hold a name
    // to this one rule.
    public static string? NameRefusal(string name) =>
        name.Length == 0 || string.IsNullOrWhiteSpace(name) ? "is empty"
        : name.Length > NameLength ? $"is longer than {NameLength} characters"
        : name.Trim().Length != name.Length ? "begins or ends with a space"
        : name.Any(char.IsControl) ? "holds a control character"
        : Refusal(name) ?? LinkRefusal(name);
}
