using System.Globalization;
using NtfyDesktop.Core.Localization;

namespace NtfyDesktop.Tests.Localization;

public class MessageFormatTests
{
    private static string En(string pattern, params object?[] args) =>
        MessageFormat.Format(pattern, args, "en", CultureInfo.InvariantCulture);

    private static string Ru(string pattern, params object?[] args) =>
        MessageFormat.Format(pattern, args, "ru", CultureInfo.InvariantCulture);

    [Fact]
    public void PassesLiteralTextThrough() =>
        Assert.Equal("No notifications", En("No notifications"));

    [Fact]
    public void SubstitutesSimpleArgument() =>
        Assert.Equal("Messages from alerts.", En("Messages from {0}.", "alerts"));

    [Fact]
    public void LeavesUnresolvableArgumentEmpty() =>
        Assert.Equal("Version  is ready", En("Version {3} is ready", "0.1"));

    [Theory]
    [InlineData(1, "1 message")]
    [InlineData(5, "5 messages")]
    public void PicksEnglishPluralForm(int count, string expected) =>
        Assert.Equal(expected, En("{0, plural, one {# message} other {# messages}}", count));

    [Theory]
    [InlineData(1, "1 сообщение")]
    [InlineData(3, "3 сообщения")]
    [InlineData(7, "7 сообщений")]
    [InlineData(21, "21 сообщение")]
    [InlineData(14, "14 сообщений")]
    public void PicksRussianPluralForm(int count, string expected) =>
        Assert.Equal(expected, Ru(
            "{0, plural, one {# сообщение} few {# сообщения} many {# сообщений}}", count));

    [Fact]
    public void FallsBackToOtherWhenTheCategoryIsAbsent() =>
        Assert.Equal("5 items", Ru("{0, plural, other {# items}}", 5));

    [Fact]
    public void PrefersAnExactMatchOverTheCategory() =>
        Assert.Equal("nothing", En("{0, plural, =0 {nothing} one {# message} other {# messages}}", 0));

    [Fact]
    public void SubstitutesOtherArgumentsInsideABranch() =>
        Assert.Equal("2 messages in alerts",
            En("{0, plural, one {# message in {1}} other {# messages in {1}}}", 2, "alerts"));

    [Fact]
    public void NestsPluralsInsidePlurals() =>
        Assert.Equal("2 packs, 1 rule",
            En("{0, plural, other {# packs, {1, plural, one {# rule} other {# rules}}}}", 2, 1));

    [Fact]
    public void ChoosesASelectBranch() =>
        Assert.Equal("on the dev channel",
            En("on the {0, select, dev {dev} other {stable}} channel", "dev"));

    [Fact]
    public void FallsBackToTheOtherSelectBranch() =>
        Assert.Equal("on the stable channel",
            En("on the {0, select, dev {dev} other {stable}} channel", "beta"));

    [Fact]
    public void UnquotesADoubledApostrophe() =>
        Assert.Equal("Don't", En("Don''t"));

    [Fact]
    public void KeepsALoneApostropheThatIsJustPunctuation() =>
        Assert.Equal("l'action", En("l'action"));

    [Fact]
    public void TreatsAQuotedBraceAsLiteral() =>
        Assert.Equal("{0} is a placeholder", En("'{0}' is a placeholder", "x"));

    [Fact]
    public void FallsBackToTheRawValueForAnUnsupportedArgumentType() =>
        Assert.Equal("7", En("{0, number, integer}", 7));

    [Fact]
    public void ReturnsThePatternRatherThanThrowingOnMalformedInput() =>
        Assert.Equal("{0, plural, one {oops}", En("{0, plural, one {oops}", 1));

    [Fact]
    public void FormatsNumbersWithTheGivenCulture()
    {
        var german = CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal("1,5 MB", MessageFormat.Format("{0} MB", new object?[] { 1.5 }, "de", german));
    }

    /// <summary>Ordinals are their own CLDR table. English cardinal has two forms, English
    /// ordinal has four, so borrowing the cardinal rule here renders "2th".</summary>
    [Theory]
    [InlineData(1, "1st")]
    [InlineData(2, "2nd")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(13, "13th")]
    [InlineData(21, "21st")]
    [InlineData(22, "22nd")]
    [InlineData(23, "23rd")]
    public void PicksEnglishOrdinalForm(int count, string expected) =>
        Assert.Equal(expected, En("{0, selectordinal, one {#st} two {#nd} few {#rd} other {#th}}", count));

    /// <summary>An offset shifts what the category and '#' see, while an exact =N branch still
    /// matches the count as passed. This is the "you and 2 others" shape.</summary>
    [Theory]
    [InlineData(0, "nobody else")]
    [InlineData(1, "you and 0 others")]
    [InlineData(2, "you and 1 other")]
    [InlineData(4, "you and 3 others")]
    public void AppliesAPluralOffset(int count, string expected) =>
        Assert.Equal(expected, En(
            "{0, plural, offset:1 =0 {nobody else} one {you and # other} other {you and # others}}", count));

    [Fact]
    public void ACountAtTheEdgeOfTheNumericRangeDoesNotThrow() =>
        Assert.Equal("many", Ru("{0, plural, one {one} few {few} many {many}}", int.MinValue));

    /// <summary>A translation file is user-supplied, so a pathologically nested pattern must
    /// degrade like any other malformed one instead of overflowing the stack, which is not an
    /// exception but the process disappearing.</summary>
    [Fact]
    public void DeeplyNestedPatternDegradesInsteadOfCrashing()
    {
        var pattern = string.Concat(Enumerable.Repeat("{0, plural, other {", 500))
                      + "#"
                      + string.Concat(Enumerable.Repeat("}}", 500));

        Assert.Equal(pattern, En(pattern, 1));
    }
}
