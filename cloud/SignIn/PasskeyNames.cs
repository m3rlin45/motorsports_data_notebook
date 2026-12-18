using System.Globalization;
using System.Text;

namespace InfernoCloud.SignIn;

/// <summary>
/// The name a user gives a passkey (#434 B2): trimmed, 1 to 60 characters, none of them a control
/// or a format character. It is put in the page as text, and in no log, event or audit row. The database holds
/// the same shape (0009, <c>credential_label_shape</c>).
/// </summary>
public static class PasskeyNames
{
    /// <summary>The most characters a name may have, as the database counts them (code points).</summary>
    public const int Length = 60;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// A name as it is kept: the text trimmed, or null where it is not a name (empty once trimmed,
    /// longer than <see cref="Length"/> characters, holding a control or a format character, such
    /// as a zero-width space, a mark that turns text round or a tag, or a lone half of a surrogate
    /// pair).
    /// </summary>
    public static string? Kept(string typed)
    {
        var name = typed.Trim();
        if (name.Length == 0)
        {
            return null;
        }

        try
        {
            Strict.GetByteCount(name);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }

        var runes = name.EnumerateRunes().ToArray();
        return runes.Length <= Length && !runes.Any(Unseen) ? name : null;
    }

    private static bool Unseen(Rune each) =>
        Rune.IsControl(each) || Rune.GetUnicodeCategory(each) == UnicodeCategory.Format;
}
