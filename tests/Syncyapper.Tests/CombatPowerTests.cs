using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class CombatPowerTests
{
    private const int ThousandsBelow = 10_000;

    [Theory]
    [InlineData("209.1k", 209_100)]
    [InlineData("209,1k", 209_100)]
    [InlineData("209.1K", 209_100)]
    [InlineData("209.1 k", 209_100)]
    [InlineData("209.1", 209_100)]
    [InlineData("209,1", 209_100)]
    [InlineData("209", 209_000)]
    [InlineData("209k", 209_000)]
    [InlineData("209100", 209_100)]
    [InlineData("209 100", 209_100)]
    [InlineData("209,100", 209_100)]
    [InlineData("209.100", 209_100)]
    [InlineData("1.209.100", 1_209_100)]
    [InlineData("1,2m", 1_200_000)]
    [InlineData("  45.75k ", 45_750)]
    public void Parses_common_player_input(string input, int expected)
    {
        Assert.True(CombatPower.TryParse(input, ThousandsBelow, out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Ignores_no_break_space_thousands_separators()
    {
        Assert.True(CombatPower.TryParse($"209{(char)0xA0}100", ThousandsBelow, out var a));
        Assert.True(CombatPower.TryParse($"209{(char)0x202F}100", ThousandsBelow, out var b));
        Assert.Equal((209_100, 209_100), (a, b));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("209.1.2")]
    [InlineData("-5")]
    [InlineData("209kk")]
    [InlineData("99999999999m")]
    public void Rejects_garbage(string input) =>
        Assert.False(CombatPower.TryParse(input, ThousandsBelow, out _));

    [Theory]
    [InlineData(209_100, "209.1k")]
    [InlineData(209_000, "209k")]
    [InlineData(1_250_000, "1.25m")]
    [InlineData(950, "950")]
    public void Formats_compact(int value, string expected) =>
        Assert.Equal(expected, CombatPower.Format(value));
}
