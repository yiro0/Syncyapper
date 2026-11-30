using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class HelpTextTests
{
    private static readonly List<HelpLine> Lines =
    [
        new() { Command = "/register", For = HelpFor.Everyone, Pl = "Rejestruje", En = "Registers" },
        new() { Command = "/event create", For = HelpFor.Lead, Pl = "Tworzy", En = "Creates" },
        new() { Command = "/setup", For = HelpFor.Admin, Pl = "Ustawia", En = "Sets up" }
    ];

    private static string Text(bool lead, bool admin) =>
        string.Join("\n", HelpText.Build(Lines, lead, admin).Select(e => e.Description));

    [Fact]
    public void Line_has_command_then_polish_then_english()
    {
        Assert.Equal("`/register` — [PL] Rejestruje [EN] Registers", Text(lead: false, admin: false));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, true)]
    public void Shows_only_what_the_user_can_use(bool lead, bool admin, bool seesEvent, bool seesSetup)
    {
        var text = Text(lead, admin);
        Assert.Contains("/register", text);
        Assert.Equal((seesEvent, seesSetup), (text.Contains("/event create"), text.Contains("/setup")));
    }
}
