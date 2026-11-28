using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Core.Tests.Support;
using Xunit;

namespace VisualStudioTranslator.Core.Tests.Localization;

// How to Use (Help\HowToUseDialog.cs in the extension) points the user at buttons, links, menu items and settings by
// the names they are shown under, and those names are kept elsewhere: in Strings.resx and in Commands.vsct, in each
// language. Nothing in a build ties a text to the names it quotes, so these tests do, in every language, English
// included: a name changed in one place and not the other fails here rather than leaving the user looking for a
// button that is not there.
public sealed partial class HelpTextsTests
{
    private static readonly XNamespace Table = "http://schemas.microsoft.com/VisualStudio/2005-10-18/CommandTable";

    private static readonly string Resources = Repository.PathOf(["src", "VisualStudioTranslator.Vsix", "Resources"]);

    private static readonly string Commands = Repository.PathOf(["src", "VisualStudioTranslator.Vsix", "TranslatorWindow"]);

    // A help text, and the text of Strings.resx it quotes as the user sees it.
    private static readonly (string Help, string Name)[] QuotedTexts =
    [
        ("HelpHover", "ShowOriginal"),
        ("HelpWindowUse", "TranslateButton"),
        ("HelpNotTranslated", "SettingsTranslateTooltips"),
        ("HelpSlow", "SettingsUseGraphicsCard"),
        ("HelpDeclined", "NeverButton"),
    ];

    // A help text, and the command of Commands.vsct whose menu item it quotes.
    private static readonly (string Help, string Command)[] QuotedMenuItems =
    [
        ("HelpSelectionHow", "TranslateSelection"),
        ("HelpWindowOpen", "ShowTranslator"),
        ("HelpWindowErrors", "TranslateErrorMessage"),
    ];

    public static TheoryData<string> Languages => [.. TargetLanguages.Choices];

    [Theory]
    [MemberData(nameof(Languages))]
    public void HelpTexts_QuoteTheNamesTheExtensionShows(string language)
    {
        Dictionary<string, string> texts = Texts(language);

        foreach ((string help, string name) in QuotedTexts)
        {
            texts[help].Should().Contain(texts[name], $"{help} quotes {name}");
        }
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void HelpTexts_QuoteTheMenuItemsAsTheMenusShowThem(string language)
    {
        Dictionary<string, string> texts = Texts(language);

        foreach ((string help, string command) in QuotedMenuItems)
        {
            texts[help].Should().Contain(MenuText(language, command), $"{help} quotes the menu item {command}");
        }
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void HelpTexts_NameEachShortcutAsTheRestOfTheExtensionDoes(string language)
    {
        Dictionary<string, string> texts = Texts(language);
        string enter = TipKey().Match(texts["TranslateButtonTip"]).Groups[1].Value;

        // The translator's own shortcut, the same wherever it is named.
        Keys(texts["HelpWindowOpen"]).Should().Equal(Keys(texts["HelpSelectionHow"]));

        // Ctrl+Enter as the tooltip of the Translate button names it.
        enter.Should().NotBeEmpty();
        Keys(texts["HelpWindowUse"]).Should().Equal(enter);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void HelpTexts_DrawAsManyKeysAsTheEnglishOnes(string language)
    {
        Dictionary<string, string> english = Texts("en");

        foreach ((string key, string text) in Texts(language))
        {
            Keys(text).Should().HaveSameCount(Keys(english[key]), key);
        }
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Settings_AreNamedWhereTheyAre(string language)
    {
        Texts(language)["HelpSettingsWhere"].Should().Contain("Visual Studio Translator");
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void HelpMenuItem_NamesTheExtension(string language)
    {
        MenuText(language, "ShowHelp").Should().Contain("Visual Studio Translator");
    }

    private static Dictionary<string, string> Texts(string language) =>
        XDocument.Load(Path.Combine(Resources, language == "en" ? "Strings.resx" : $"Strings.{language}.resx")).Root!
            .Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? string.Empty);

    private static string MenuText(string language, string command) =>
        XDocument.Load(Path.Combine(Commands, language == "en" ? "Commands.vsct" : $"Commands.{language}.vsct"))
            .Descendants(Table + "Button")
            .Single(button => (string?)button.Attribute("id") == command)
            .Descendants(Table + "ButtonText").Single().Value;

    private static List<string> Keys(string text) => [.. KeyPattern().Matches(text).Select(match => match.Groups[1].Value)];

    // A key to press, drawn as a key: [[Ctrl+Enter]].
    [GeneratedRegex(@"\[\[(.+?)\]\]")]
    private static partial Regex KeyPattern();

    // The shortcut a tooltip names in brackets: "Translate the text (Ctrl+Enter)".
    [GeneratedRegex(@"\(([^)]+)\)")]
    private static partial Regex TipKey();
}