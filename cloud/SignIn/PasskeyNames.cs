using System.Globalization;
using System.Text;

namespace InfernoCloud.SignIn;

public static class PasskeyNames
{
    public const int Length = 60;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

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
