using SchoolFlow.Core;

namespace SchoolFlow.Tests;

public class PersonNameTests
{
    [Theory]
    [InlineData("Lindqvist_Mara", "Mara Lindqvist")]
    [InlineData("Rivera_Pat", "Pat Rivera")]
    [InlineData("Van Der Berg_Anna Maria", "Anna Maria Van Der Berg")]
    [InlineData("Smith, Pat", "Pat Smith")]
    [InlineData("Pat Principal", "Pat Principal")]
    [InlineData("  Taylor Teacher ", "Taylor Teacher")]
    [InlineData("_Odd", "Odd")]
    [InlineData("Odd_", "Odd")]
    [InlineData("someone@bergen.org", "someone@bergen.org")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Tidy_shows_first_name_first(string? raw, string expected) => Assert.Equal(expected, PersonName.Tidy(raw));

    [Fact]
    public void Given_and_surname_win_over_the_display_name() =>
        Assert.Equal("Mara Lindqvist", PersonName.From("Mara", "Lindqvist", "Lindqvist_Mara"));

    [Fact]
    public void Display_name_is_tidied_when_parts_are_missing() =>
        Assert.Equal("Mara Lindqvist", PersonName.From(null, "Lindqvist", "Lindqvist_Mara"));
}
