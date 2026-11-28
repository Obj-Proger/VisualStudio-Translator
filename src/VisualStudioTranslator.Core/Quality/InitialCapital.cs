using System.Globalization;

namespace VisualStudioTranslator.Core.Quality;

/// <summary>
/// Starts a translation with a capital letter where its original starts with one. A model now and then begins in
/// lower case, most often when the original is short, such as one item of a list, and the slip is the first thing the
/// reader sees.
/// <para>
/// Only that one letter changes, and only from lower case to upper case. A translation is left as the model wrote it
/// when the original begins in lower case, with a digit, a sign or a placeholder, when the translation begins with a
/// placeholder, when its first word is a name written with a small initial ("iOS", "jQuery"), and in a writing system
/// without capitals.
/// </para>
/// </summary>
public static class InitialCapital
{
    /// <param name="source">The protected text that was sent to the provider.</param>
    /// <param name="translation">What the provider returned for it.</param>
    /// <param name="targetLanguage">
    /// The translation's language, whose rules make the capital: Turkish turns "i" into "İ".
    /// </param>
    public static string Match(string source, string translation, string targetLanguage)
    {
        int original = FirstVisible(source);

        if (original < 0 || !char.IsUpper(source[original]))
        {
            return translation;
        }

        int start = FirstVisible(translation);

        if (start < 0 || !char.IsLower(translation[start]) || IsNameWithASmallInitial(translation, start))
        {
            return translation;
        }

        char capital = TextInfoOf(targetLanguage).ToUpper(translation[start]);

        return translation.Substring(0, start) + capital + translation.Substring(start + 1);
    }

    private static int FirstVisible(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return -1;
    }

    // "iOS", "macOS", "jQuery", "eBay": a capital further into the first word means it is written so on purpose.
    private static bool IsNameWithASmallInitial(string text, int start)
    {
        for (int i = start + 1; i < text.Length && char.IsLetterOrDigit(text[i]); i++)
        {
            if (char.IsUpper(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static TextInfo TextInfoOf(string language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language).TextInfo;
        }
        catch (ArgumentException)
        {
            // Not a language this machine knows (CultureNotFoundException is one of these): the capital is the same
            // in nearly every language, and a translation is no reason to fail over it.
            return CultureInfo.InvariantCulture.TextInfo;
        }
    }
}