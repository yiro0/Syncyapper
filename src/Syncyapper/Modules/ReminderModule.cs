using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
public sealed class ReminderModule(ReminderSettingsService reminders) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("reminders", "Show or change automatic reminders (no options = show)")]
    public async Task Reminders(
        [Summary("preset", "Which reminders to send")] ReminderPreset? preset = null,
        [Summary("custom", "Your own times, e.g. yes 1d channel; going 10m dm unless-voice")] string? custom = null,
        [Summary("event", "Only this event (default: whole server)"), Autocomplete(typeof(ManagedEventAutocomplete))] int? eventId = null)
    {
        var guildId = Context.Interaction.GuildId!.Value;
        if (custom is not null) preset ??= ReminderPreset.Custom;
        if (preset is not null)
        {
            var result = await reminders.SetAsync(guildId, Context.User.Id, eventId, preset, custom);
            if (!result.Ok)
            {
                await RespondAsync(result.Error, ephemeral: true);
                return;
            }
        }
        await RespondAsync($"{await reminders.DescribeAsync(guildId, eventId)}\n\n{ReminderRules.Syntax}", ephemeral: true);
    }
}
