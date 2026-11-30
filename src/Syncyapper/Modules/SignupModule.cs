using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

public enum SignupChoice
{
    [ChoiceDisplay("Sign up")] SignedUp,
    [ChoiceDisplay("Tentative")] Tentative,
    [ChoiceDisplay("Decline")] Declined,
    [ChoiceDisplay("Withdraw")] Withdraw
}

[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class SignupModule(EventService events, MemberService members, EventBoard board) : InteractionModuleBase<SocketInteractionContext>
{
    private const string CharacterMenu = "character";

    private ulong GuildId => Context.Interaction.GuildId!.Value;

    [SlashCommand("signup", "Sign up for an event")]
    public Task Signup(
        [Summary("event", "Which event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("response", "Default: Sign up")] SignupChoice response = SignupChoice.SignedUp,
        [Summary("character", "Which character (default: your default one)"), Autocomplete(typeof(OwnCharacterAutocomplete))] int? characterId = null) =>
        Handle(eventId, response, characterId);

    [ComponentInteraction(EventBoard.ButtonPrefix + ":*:*", ignoreGroupNames: true)]
    public Task Button(int eventId, string action) => Handle(eventId, action switch
    {
        "in" => SignupChoice.SignedUp,
        "maybe" => SignupChoice.Tentative,
        "out" => SignupChoice.Declined,
        _ => SignupChoice.Withdraw
    });

    [ComponentInteraction(CharacterMenu + ":*", ignoreGroupNames: true)]
    public async Task PickCharacter(int eventId, string[] picked)
    {
        var result = await events.SwitchCharacterAsync(GuildId, eventId, Context.User.Id, int.Parse(picked[0]));
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }

        var text = Answer(result.Value!);
        var menu = await MenuAsync(result.Value!);
        await ((SocketMessageComponent)Context.Interaction).UpdateAsync(m => { m.Content = text; m.Components = menu; });
        await board.RefreshAsync(result.Value!);
    }

    private async Task Handle(int eventId, SignupChoice choice, int? characterId = null)
    {
        SignupStatus? status = choice switch
        {
            SignupChoice.SignedUp => SignupStatus.SignedUp,
            SignupChoice.Tentative => SignupStatus.Tentative,
            SignupChoice.Declined => SignupStatus.Declined,
            _ => null
        };

        var result = await events.RespondAsync(GuildId, eventId, Context.User.Id, status, characterId);
        if (!result.Ok)
        {
            var current = await events.GetAsync(GuildId, eventId);
            var sameAnswer = current is { Status: EventStatus.Open } && status is not null && Mine(current)?.Status == status;
            await RespondAsync(result.Error, components: sameAnswer ? await MenuAsync(current!) : null, ephemeral: true);
            return;
        }

        await RespondAsync(status is null ? $"You withdrew from **{result.Value!.Sanctuary}**." : Answer(result.Value!),
            components: await MenuAsync(result.Value!), ephemeral: true);
        await board.RefreshAsync(result.Value!);
    }

    private Signup? Mine(SanctuaryEvent ev) => ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == Context.User.Id);

    private string Answer(SanctuaryEvent ev)
    {
        var mine = Mine(ev)!;
        return $"You're **{EventService.Label(mine.Status)}** for **{ev.Sanctuary}**"
             + (mine.Status == SignupStatus.Declined ? "." : $" as **{mine.Character.FullName}**.");
    }

    /// <summary>Asks which character to bring. Null when there's nothing to choose.</summary>
    private async Task<MessageComponent?> MenuAsync(SanctuaryEvent ev)
    {
        if (Mine(ev) is not { } mine || mine.Status == SignupStatus.Declined) return null;
        var characters = await members.CharactersAsync(GuildId, Context.User.Id);
        if (characters.Count < 2) return null;

        var menu = new SelectMenuBuilder().WithCustomId($"{CharacterMenu}:{ev.Id}").WithPlaceholder("Which character?");
        foreach (var c in characters)
            menu.AddOption(c.FullName, c.Id.ToString(), $"{c.Class} · CP {CombatPower.Format(c.CombatPower)}", isDefault: c.Id == mine.CharacterId);
        return new ComponentBuilder().WithSelectMenu(menu).Build();
    }
}
