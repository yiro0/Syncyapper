using Discord.Interactions;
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
public sealed class SignupModule(EventService events, EventBoard board) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("signup", "Sign up for an event")]
    public Task Signup(
        [Summary("event", "Which event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("response", "Default: Sign up")] SignupChoice response = SignupChoice.SignedUp) =>
        Handle(eventId, response);

    // Buttons on the event post: evt:<id>:<action>
    [ComponentInteraction(EventBoard.ButtonPrefix + ":*:*", ignoreGroupNames: true)]
    public Task Button(int eventId, string action) => Handle(eventId, action switch
    {
        "in" => SignupChoice.SignedUp,
        "maybe" => SignupChoice.Tentative,
        "out" => SignupChoice.Declined,
        _ => SignupChoice.Withdraw
    });

    private async Task Handle(int eventId, SignupChoice choice)
    {
        SignupStatus? status = choice switch
        {
            SignupChoice.SignedUp => SignupStatus.SignedUp,
            SignupChoice.Tentative => SignupStatus.Tentative,
            SignupChoice.Declined => SignupStatus.Declined,
            _ => null
        };

        var result = await events.RespondAsync(eventId, Context.User.Id, status);
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }

        await RespondAsync(status is null
                ? $"You withdrew from **{result.Value!.Sanctuary}**."
                : $"You're **{EventService.Label(status.Value)}** for **{result.Value!.Sanctuary}**.",
            ephemeral: true);
        await board.RefreshAsync(result.Value);
    }
}
