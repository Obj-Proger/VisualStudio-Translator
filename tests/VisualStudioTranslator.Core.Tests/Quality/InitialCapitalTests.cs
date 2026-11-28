using AwesomeAssertions;
using VisualStudioTranslator.Core.Quality;
using Xunit;

namespace VisualStudioTranslator.Core.Tests.Quality;

public sealed class InitialCapitalTests
{
    [Fact]
    public void Match_TranslationBeginsInLowerCase_GetsTheCapitalOfTheOriginal()
    {
        InitialCapital.Match("Gets or sets the value.", "получает или задаёт значение.", "ru")
            .Should().Be("Получает или задаёт значение.");
    }

    [Theory]
    [InlineData("Gets or sets the value.", "Получает или задаёт значение.")]
    [InlineData("returns the value", "возвращает значение")]
    [InlineData("3D models are drawn here.", "трёхмерные модели рисуются здесь.")]
    [InlineData("(Optional) The name.", "(необязательно) имя.")]
    public void Match_NothingToMatch_LeavesTheTranslationAsItIs(string source, string translation)
    {
        InitialCapital.Match(source, translation, "ru").Should().Be(translation);
    }

    [Theory]
    [InlineData("⟦0⟧ Gets the value.", "⟦0⟧ получает значение.")]
    [InlineData("Returns ⟦0⟧ for none.", "⟦0⟧ возвращается, если нет.")]
    public void Match_PlaceholderFirst_LeavesTheTranslationAsItIs(string source, string translation)
    {
        InitialCapital.Match(source, translation, "ru").Should().Be(translation);
    }

    [Fact]
    public void Match_TurkishI_BecomesTheDottedCapital()
    {
        InitialCapital.Match("Requested value was not found.", "istenen değer bulunamadı.", "tr")
            .Should().Be("İstenen değer bulunamadı.");
    }

    [Fact]
    public void Match_WritingWithoutCapitals_IsLeftAsItIs()
    {
        InitialCapital.Match("Gets the value.", "获取值。", "zh-Hans").Should().Be("获取值。");
    }

    [Fact]
    public void Match_NameWrittenWithASmallInitial_IsLeftAsItIs()
    {
        InitialCapital.Match("Apps for iOS are signed.", "iOS-приложения подписываются.", "ru")
            .Should().Be("iOS-приложения подписываются.");
    }

    [Fact]
    public void Match_SpaceBeforeTheFirstWord_IsKept()
    {
        InitialCapital.Match(" Gets the value.", "  получает значение.", "ru").Should().Be("  Получает значение.");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Gets the value.", "")]
    [InlineData("Gets the value.", "   ")]
    public void Match_NothingThere_ReturnsWhatItWasGiven(string source, string translation)
    {
        InitialCapital.Match(source, translation, "ru").Should().Be(translation);
    }

    [Fact]
    public void Match_LanguageNotKnown_StillGivesTheCapital()
    {
        InitialCapital.Match("Gets the value.", "получает значение.", "xx-QQ")
            .Should().Be("Получает значение.");
    }
}