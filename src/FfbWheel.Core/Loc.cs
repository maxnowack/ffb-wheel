using System.Globalization;

namespace FfbWheel;

/// <summary>
/// The language of the texts users see: German if Windows is set to German, English otherwise.
/// The code holds the English text; the German one comes from <see cref="German.Texts"/>.
/// </summary>
public static class Loc
{
    public static bool IsGerman { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    public static string T(string english) => Translate(english, IsGerman);

    /// <summary>For texts with values: <c>Loc.F($"Error: {message}")</c>.</summary>
    public static string F(FormattableString english) => Translate(english, IsGerman);

    internal static string Translate(string english, bool toGerman) =>
        toGerman && German.Texts.TryGetValue(english, out var german) ? german : english;

    internal static string Translate(FormattableString english, bool toGerman) =>
        string.Format(CultureInfo.CurrentCulture, Translate(english.Format, toGerman), english.GetArguments());
}
