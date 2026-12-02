using Discord;
using Discord.Interactions;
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
public sealed class SignupModule(EventService events, MemberService members, EventBoard board, EventPosts posts, ClassIcons icons) : BotModule
{
    private const string CharacterMenu = "character";
    private const string ConfirmNo = "confirm-no";
    private const string KeepAnswer = "keep-answer";

    [SlashCommand("signup", "Answer an event: Yes or No")]
    public Task Signup(
        [Summary("event", "Which event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("response", "Default: Yes")] SignupChoice response = SignupChoice.Yes,
        [Summary("character", "Which character (default: your default one)"), Autocomplete(typeof(OwnCharacterAutocomplete))] int? characterId = null) =>
        response == SignupChoice.Yes ? Handle(eventId, SignupStatus.SignedUp, characterId) : AskNo(eventId);

    [ComponentInteraction(EventBoard.ButtonPrefix + ":*:*", ignoreGroupNames: true)]
    public Task Button(int eventId, string action) => action switch
    {
        EventBoard.YesAction => Handle(eventId, SignupStatus.SignedUp),
        EventBoard.NoAction => AskNo(eventId),
        _ => OldButton(eventId)
    };

    /// <summary>A button from a post made by an older version: replace the post's buttons with the current ones.</summary>
    private async Task OldButton(int eventId)
    {
        await FollowupAsync("This post was outdated and has been updated. Please answer Yes or No.", ephemeral: true);
        if (await events.GetAsync(GuildId, eventId) is { } ev) await posts.RefreshAsync(ev);
    }

    [ComponentInteraction(CharacterMenu + ":*", ignoreGroupNames: true)]
    public async Task PickCharacter(int eventId, string[] picked)
    {
        var result = await events.SwitchCharacterAsync(GuildId, eventId, Context.User.Id, int.Parse(picked[0]));
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }

        var updated = await posts.RefreshAsync(result.Value!);
        await ReplaceMessage(Answer(result.Value!) + Outdated(updated), await MenuAsync(result.Value!));
    }

    private async Task AskNo(int eventId)
    {
        var check = await events.CheckAnswerAsync(GuildId, eventId, Context.User.Id, SignupStatus.Declined);
        if (!check.Ok)
        {
            await FollowupAsync(check.Error, ephemeral: true);
            return;
        }

        await FollowupAsync($"Are you sure you can't make it to **{check.Value!.Sanctuary}**?", ephemeral: true,
            components: new ComponentBuilder()
                .WithButton("I can't", $"{ConfirmNo}:{eventId}", ButtonStyle.Danger)
                .WithButton("Go back", KeepAnswer, ButtonStyle.Secondary)
                .Build());
    }

    [ComponentInteraction(ConfirmNo + ":*", ignoreGroupNames: true)]
    public async Task ConfirmedNo(int eventId)
    {
        var result = await events.RespondAsync(GuildId, eventId, Context.User.Id, SignupStatus.Declined);
        if (!result.Ok)
        {
            await ReplaceMessage(result.Error!);
            return;
        }
        var updated = await posts.RefreshAsync(result.Value!);
        await ReplaceMessage(Answer(result.Value!) + Outdated(updated));
    }

    [ComponentInteraction(KeepAnswer, ignoreGroupNames: true)]
    public Task KeptAnswer() => ReplaceMessage("Nothing changed.");

    /// <summary>Replaces the private message the clicked button is on and removes its buttons.</summary>
    private Task ReplaceMessage(string text, MessageComponent? components = null) =>
        ModifyOriginalResponseAsync(m =>
        {
            m.Content = text;
            m.Components = components ?? new ComponentBuilder().Build();
        });

    private async Task Handle(int eventId, SignupStatus status, int? characterId = null)
    {
        var result = await events.RespondAsync(GuildId, eventId, Context.User.Id, status, characterId);
        if (!result.Ok)
        {
            var current = await events.GetAsync(GuildId, eventId);
            var sameAnswer = current is { Status: EventStatus.Open } && Mine(current)?.Status == status;
            await FollowupAsync(result.Error, components: sameAnswer ? await MenuAsync(current!) : null, ephemeral: true);
            return;
        }

        var updated = await posts.RefreshAsync(result.Value!);
        await FollowupAsync(Answer(result.Value!) + Outdated(updated), components: await MenuAsync(result.Value!), ephemeral: true);
    }

    private Signup? Mine(SanctuaryEvent ev) => ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == Context.User.Id);

    private string Answer(SanctuaryEvent ev)
    {
        var mine = Mine(ev)!;
        return $"Your answer for **{ev.Sanctuary}**: **{EventService.Label(mine.Status)}**"
             + (mine.Status == SignupStatus.Declined ? "." : $" as **{mine.Character.FullName}**.")
             + (board.Waitlist(ev).Contains(mine) ? "\nAll places for your class are taken, so you're on the **waitlist**. You won't be pinged unless a place opens up or a Lead puts you in a party." : "");
    }

    /// <summary>Asks which character to bring. Null when there's nothing to choose.</summary>
    private async Task<MessageComponent?> MenuAsync(SanctuaryEvent ev)
    {
        if (Mine(ev) is not { } mine || mine.Status == SignupStatus.Declined) return null;
        var characters = await members.CharactersAsync(GuildId, Context.User.Id);
        if (characters.Count < 2) return null;

        var menu = new SelectMenuBuilder().WithCustomId($"{CharacterMenu}:{ev.Id}").WithPlaceholder("Which character?");
        foreach (var c in characters)
            menu.AddOption(c.FullName, c.Id.ToString(), $"{c.Class}{CombatPower.Suffix(c.CombatPower)}", emote: icons.Find(c.Class), isDefault: c.Id == mine.CharacterId);
        return new ComponentBuilder().WithSelectMenu(menu).Build();
    }
}
