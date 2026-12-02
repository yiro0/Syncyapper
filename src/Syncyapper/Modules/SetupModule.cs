using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.Administrator)]
[RequireAdmin]
public sealed class SetupModule(GuildSettingsService settings) : BotModule
{
    [SlashCommand("setup", "Set up the bot for this server (no options = show current settings)")]
    public async Task Setup(
        [Summary("lead_role", "Add a role that manages events")] IRole? leadRole = null,
        [Summary("member_role", "Add a role that can sign up")] IRole? memberRole = null,
        [Summary("remove_role", "Take bot access away from a role")] IRole? removeRole = null,
        [Summary("signup_channel", "Default channel for event posts")] ITextChannel? signupChannel = null,
        [Summary("log_channel", "Channel for bot logs")] ITextChannel? logChannel = null,
        [Summary("voice_channel", "Voice channel people meet in")] IVoiceChannel? voiceChannel = null,
        [Summary("logging", "How much to log")] LogLevelSetting? logging = null,
        [Summary("close_minutes", "Minutes before the start when members' sign-ups close (0 = at start)")] int? closeMinutes = null,
        [Summary("time_zone", "Time zone Leads type event times in, e.g. Europe/Warsaw"), Autocomplete(typeof(TimeZoneAutocomplete))] string? timeZone = null)
    {
        var input = new SetupInput(leadRole?.Id, memberRole?.Id, removeRole?.Id, signupChannel?.Id, logChannel?.Id, logging, voiceChannel?.Id, closeMinutes, timeZone);

        GuildSettings? current;
        if (input == new SetupInput())
        {
            current = await settings.GetAsync(GuildId);
        }
        else
        {
            var result = await settings.UpdateAsync(GuildId, Context.User.Id, input);
            if (!result.Ok)
            {
                await FollowupAsync(result.Error, ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }
            current = result.Value;
        }
        await FollowupAsync(embed: Render(current ?? new GuildSettings()), ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    private Embed Render(GuildSettings s) => new EmbedBuilder()
        .WithTitle("Server setup")
        .AddField("Lead roles", Roles(s, RoleKind.Lead))
        .AddField("Member roles", Roles(s, RoleKind.Member))
        .AddField("Sign-up channel", Channel(s.SignupChannelId, "where the command is used"), inline: true)
        .AddField("Voice channel", Channel(s.VoiceChannelId, "not set"), inline: true)
        .AddField("Log channel", Channel(s.LogChannelId, "none"), inline: true)
        .AddField("Logging", s.Logging.ToString(), inline: true)
        .AddField("Sign-ups close", settings.CloseMinutesBefore(s) is var m and > 0 ? $"{m} min before start" : "at start", inline: true)
        .AddField("Time zone", settings.TimeZone(s), inline: true)
        .Build();

    private static string Roles(GuildSettings s, RoleKind kind)
    {
        var mentions = s.Roles.Where(r => r.Kind == kind).Select(r => r.RoleId == s.GuildId ? "@everyone" : $"<@&{r.RoleId}>").ToList();
        return mentions.Count == 0 ? "not set" : string.Join(" ", mentions);
    }

    private static string Channel(ulong? id, string fallback) => id is { } c ? $"<#{c}>" : fallback;
}
