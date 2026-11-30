using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

public enum SignupChoice
{
    Yes,
    No
}

[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class SignupModule(EventService events, MemberService members, EventBoard board, ClassIcons icons) : InteractionModuleBase<SocketInteractionContext>
{
    private const string CharacterMenu = "character";

    private ulong GuildId => Context.Interaction.GuildId!.Value;

    [SlashCommand("signup", "Answer an event: Yes or No")]
    public Task Signup(
        [Summary("event", "Which event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("response", "Default: Yes")] SignupChoice response = SignupChoice.Yes,
        [Summary("character", "Which character (default: your default one)"), Autocomplete(typeof(OwnCharacterAutocomplete))] int? characterId = null) =>
        Handle(eventId, response == SignupChoice.Yes ? SignupStatus.SignedUp : SignupStatus.Declined, characterId);

    [ComponentInteraction(EventBoard.ButtonPrefix + ":*:*", ignoreGroupNames: true)]
    public Task Button(int eventId, string action) => action switch
    {
        EventBoard.YesAction => Handle(eventId, SignupStatus.SignedUp),
        EventBoard.NoAction => Handle(eventId, SignupStatus.Declined),
        _ => OldButton(eventId)
    };

    /// <summary>A button from a post made by an older version: replace the post's buttons with the current ones.</summary>
    private async Task OldButton(int eventId)
    {
        await RespondAsync("This post was outdated and has been updated. Please answer Yes or No.", ephemeral: true);
        if (await events.GetAsync(GuildId, eventId) is { } ev) await board.RefreshAsync(ev);
    }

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

    private async Task Handle(int eventId, SignupStatus status, int? characterId = null)
    {
        var result = await events.RespondAsync(GuildId, eventId, Context.User.Id, status, characterId);
        if (!result.Ok)
        {
            var current = await events.GetAsync(GuildId, eventId);
            var sameAnswer = current is { Status: EventStatus.Open } && Mine(current)?.Status == status;
            await RespondAsync(result.Error, components: sameAnswer ? await MenuAsync(current!) : null, ephemeral: true);
            return;
        }

        await RespondAsync(Answer(result.Value!),
            components: await MenuAsync(result.Value!), ephemeral: true);
        await board.RefreshAsync(result.Value!);
    }

    private Signup? Mine(SanctuaryEvent ev) => ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == Context.User.Id);

    private string Answer(SanctuaryEvent ev)
    {
        var mine = Mine(ev)!;
        return $"Your answer for **{ev.Sanctuary}**: **{EventService.Label(mine.Status)}**"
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
            menu.AddOption(c.FullName, c.Id.ToString(), $"{c.Class} · CP {CombatPower.Format(c.CombatPower)}", emote: icons.Find(c.Class), isDefault: c.Id == mine.CharacterId);
        return new ComponentBuilder().WithSelectMenu(menu).Build();
    }
}
