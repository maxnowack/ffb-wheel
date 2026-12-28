using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace FfbWheel.Tests;

public class LocTests
{
    /// <summary>The other tests check English texts, no matter how this computer is set.</summary>
    [ModuleInitializer]
    internal static void UseEnglish() => Loc.IsGerman = false;

    [Fact]
    public void Texts_follow_the_language()
    {
        var name = "NFS Heat";
        FormattableString withValue = $"{name}: set up.";
        Assert.Equal("Fertig.", Loc.Translate("Done.", toGerman: true));
        Assert.Equal("Done.", Loc.Translate("Done.", toGerman: false));
        Assert.Equal("NFS Heat: eingerichtet.", Loc.Translate(withValue, toGerman: true));
        Assert.Equal("NFS Heat: set up.", Loc.Translate(withValue, toGerman: false));
        Assert.Equal("Not in the table", Loc.Translate("Not in the table", toGerman: true));
    }

    [Fact]
    public void Every_text_in_the_code_has_a_German_translation()
    {
        var used = new HashSet<string>();
        foreach (var file in SourceFiles())
        {
            var code = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(code, """Loc\.T\("((?:[^"\\]|\\.)*)"\)"""))
            {
                used.Add(Unescape(m.Groups[1].Value));
            }
        }

        Assert.True(used.Count > 150);
        Assert.Equal([], used.Where(t => !German.Texts.ContainsKey(t)));
    }

    [Fact]
    public void Translations_use_the_same_values()
    {
        static string[] Values(string text) =>
            Regex.Matches(text, @"\{\d+[^}]*\}").Select(m => m.Value).Order().ToArray();
        Assert.All(German.Texts, t => Assert.Equal(Values(t.Key), Values(t.Value)));
    }

    [Fact]
    public void Code_contains_no_German_letters_outside_the_translations()
    {
        Assert.Equal([], SourceFiles().Where(f => Path.GetFileName(f) != "German.cs" && Regex.IsMatch(File.ReadAllText(f), "[äöüßÄÖÜ]")));
    }

    private static string Unescape(string text) =>
        text.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\\"", "\"").Replace(@"\\", @"\");

    private static IEnumerable<string> SourceFiles([CallerFilePath] string here = "") =>
        Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(d => d is "obj" or "bin"));
}
