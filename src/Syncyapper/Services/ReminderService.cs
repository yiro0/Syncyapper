using Discord;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public enum PingWho
{
    Yes,
    NoReaction,
    InParty,
    WithoutParty
}

/// <summary>Decides who gets pinged and when. Every ping is recorded before it's sent, so none is sent twice.</summary>
public sealed class ReminderService(
    BotDbContext db,
    AuditLog audit,
    INotifier notifier,
    TimeProvider clock,
    IOptionsSnapshot<SanctuaryOptions> sanctuary,
    IOptionsSnapshot<ReminderOptions> options,
    ILogger<ReminderService> logger)
{
    private const int DiscordMessageMax = 2000;
    private const int DiscordMentionsMax = 100;

    public const string TakeOverButton = "take-over";
    private const string MissingRule = "missing";

    private ReminderOptions Opt => options.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private IReadOnlyList<PartyTemplate> Layout => sanctuary.Value.Parties;

    public async Task RunAsync()
    {
        var now = Now;
        var ids = await db.Events
            .Where(e => e.Status != EventStatus.Cancelled && e.StartsAtUtc > now && e.MessageId != 0)
            .Select(e => new { e.Id, e.GuildId })
            .ToListAsync();

        foreach (var id in ids.Where(e => notifier.Serves(e.GuildId)).Select(e => e.Id))
        {
            foreach (var step in new Func<SanctuaryEvent, GuildSettings?, Task>[] { RemindAsync, RemindPeopleAsync, TellPartiesAsync, AskLeadAsync, TellMissingAsync })
            {
                try
                {
                    db.ChangeTracker.Clear();
                    var ev = await Load(id);
                    var settings = await db.GuildSettings.Include(g => g.Roles).FirstOrDefaultAsync(g => g.GuildId == ev.GuildId);
                    await step(ev, settings);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Pings for event {Event} failed", id);
                }
            }
        }
        db.ChangeTracker.Clear();
    }

    /// <summary>A Lead pings a group by hand in the event's channel.</summary>
    public async Task<Result<int>> PingAsync(ulong guildId, int eventId, ulong leadId, PingWho who, string? message)
    {
        var ev = await db.Events
            .Include(e => e.Signups).ThenInclude(s => s.Member)
            .Include(e => e.Signups).ThenInclude(s => s.Character)
            .FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == eventId);
        if (ev is null) return Result<int>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<int>.Fail("That event is cancelled.");
        if (message is not null && message.Length > Opt.ManualPingMaxLength)
            return Result<int>.Fail($"The message can be at most {Opt.ManualPingMaxLength} characters.");

        var ready = ev.ManualPingAtUtc?.AddSeconds(Opt.ManualPingRepeatSeconds);
        if (ev.ManualPingGroup == who.ToString() && ready > Now)
            return Result<int>.Fail($"That group was just pinged. Try again {Relative(ready.Value)}.");

        var (title, users) = who switch
        {
            PingWho.Yes => ("Signed up", Yes(ev).Select(UserId).ToList()),
            PingWho.InParty => ("In a party", Yes(ev).Where(IsPlaced).Select(UserId).ToList()),
            PingWho.WithoutParty => ("Without a party", Yes(ev).Where(s => !IsPlaced(s)).Select(UserId).ToList()),
            _ => ("No answer yet", await NoReactionAsync(ev))
        };
        users = Present(ev, users);
        if (users.Count == 0) return Result<int>.Fail("There's nobody to ping.");

        ev.ManualPingAtUtc = Now;
        ev.ManualPingGroup = who.ToString();
        await db.SaveChangesAsync();
        var intro = Headline(ev) + (string.IsNullOrWhiteSpace(message) ? "" : $"\n{message.Trim()}");
        await ReplaceAsync(ev, $"manual-{who}", ev.ChannelId, Pings(intro, [(title, users)]));
        await audit.BasicAsync(guildId, leadId, "ping", eventId: ev.Id, details: $"{title}: {users.Count}");
        return Result<int>.Success(users.Count);
    }

    /// <summary>A Lead reminds one person right away. Unlike group pings, there's no waiting time between these.</summary>
    public async Task<Result<bool>> NudgeAsync(ulong guildId, int eventId, ulong leadId, ulong userId, bool dm)
    {
        var result = await NudgeAsync(guildId, eventId, leadId, [userId], dm);
        return result.Ok ? Result<bool>.Success(true) : Result<bool>.Fail(result.Error!);
    }

    /// <summary>
    /// A Lead reminds some people right away: each by DM, or all in one channel message.
    /// People who aren't registered are skipped. Returns who was reminded.
    /// </summary>
    public async Task<Result<IReadOnlyList<ulong>>> NudgeAsync(ulong guildId, int eventId, ulong leadId, IReadOnlyList<ulong> userIds, bool dm)
    {
        var ev = await db.Events
            .Include(e => e.Signups).ThenInclude(s => s.Member)
            .FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == eventId);
        if (ev is null) return Result<IReadOnlyList<ulong>>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<IReadOnlyList<ulong>>.Fail("That event is cancelled.");

        var users = new List<ulong>();
        foreach (var userId in userIds.Distinct())
            if (notifier.IsInServer(guildId, userId) && await db.Members.AnyAsync(m => m.GuildId == guildId && m.DiscordUserId == userId && m.IsRegistered))
                users.Add(userId);
        if (users.Count == 0)
            return Result<IReadOnlyList<ulong>>.Fail(userIds.Count == 1 ? $"<@{userIds[0]}> isn't registered here." : "None of them are registered here.");

        bool Answered(ulong userId) => ev.Signups.Any(s => s.Member.DiscordUserId == userId);
        var meet = ev.VoiceChannelId is { } voice ? $"Meet in <#{voice}>" : "";
        const string answer = "Please click Yes or No on the event";
        string Text(ulong userId) => Headline(ev) + (Answered(userId) ? meet.Length == 0 ? "" : $"\n{meet}." : $"\n{answer}.");

        var kind = users.Count == 1 ? $"person-{users[0]}" : $"people-{string.Join('-', users.Order())}";
        if (dm) await DirectAsync(ev, kind, ev.ChannelId, users.Select(u => (u, Text(u))));
        else if (users.Count == 1) await ReplaceAsync(ev, kind, ev.ChannelId, [new Ping($"<@{users[0]}> {Text(users[0])}", [users[0]], [])]);
        else await ReplaceAsync(ev, kind, ev.ChannelId, Pings(Headline(ev),
            [(meet, users.Where(Answered).ToList()), (answer, users.Where(u => !Answered(u)).ToList())]));
        foreach (var userId in users)
            await audit.BasicAsync(guildId, leadId, "ping-person", userId, ev.Id, dm ? "dm" : "channel");
        return Result<IReadOnlyList<ulong>>.Success(users);
    }

    /// <summary>Tells one person something about an event privately, or in its channel if their DMs are closed.</summary>
    public Task TellAsync(SanctuaryEvent ev, ulong userId, string text) =>
        DirectAsync(ev, $"tell-{userId}", ev.ChannelId, [(userId, $"{Headline(ev)}\n{text}")]);

    /// <summary>Pings everyone who said Yes or hasn't answered about the event's new time.</summary>
    public async Task AnnounceRescheduleAsync(SanctuaryEvent ev, DateTime before)
    {
        var users = Present(ev, [.. Yes(ev).Select(UserId), .. await NoReactionAsync(ev)]);
        if (users.Count == 0) return;
        await ReplaceAsync(ev, "reschedule", ev.ChannelId,
            Pings($"{Headline(ev)}\nMoved from {Full(before)} to {Full(ev.StartsAtUtc)}. Please check your answer.", [("", users)]));
    }

    private async Task RemindAsync(SanctuaryEvent ev, GuildSettings? settings)
    {
        var due = new List<ReminderRule>();
        foreach (var rule in Rules(ev, settings))
        {
            if (rule.DueAt(ev.StartsAtUtc, Now, TimeSpan.FromMinutes(Opt.GraceMinutes)) is not { } at) continue;
            if (at < ev.CreatedAtUtc.AddMinutes(rule.Dm ? 0 : Opt.MinEventAgeMinutes)) continue;
            if (await db.SentReminders.AnyAsync(s => s.EventId == ev.Id && s.Rule == rule.Key && s.DueAtUtc == at)) continue;
            db.SentReminders.Add(new SentReminder { EventId = ev.Id, Rule = rule.Key, DueAtUtc = at });
            due.Add(rule);
        }
        if (due.Count == 0) return;
        await db.SaveChangesAsync();

        var voice = ev.VoiceChannelId is { } v ? notifier.InVoice(ev.GuildId, v) : new HashSet<ulong>();
        var sections = new List<(string, List<ulong>)>();
        foreach (var group in due.Where(r => !r.Dm).GroupBy(r => r.Audience).OrderBy(g => g.Key))
        {
            var users = await AudienceAsync(ev, group.Key);
            if (group.All(r => r.UnlessVoice)) users = users.Where(u => !voice.Contains(u)).ToList();
            sections.Add((group.Key == Audience.NoReaction ? "No answer yet, please click Yes or No" : "Reminder", users));
        }
        sections.RemoveAll(s => s.Item2.Count == 0);
        if (sections.Count > 0) await ReplaceAsync(ev, "reminder", ev.ChannelId, Pings(Headline(ev), sections));

        var direct = new HashSet<ulong>();
        foreach (var rule in due.Where(r => r.Dm))
            direct.UnionWith((await AudienceAsync(ev, rule.Audience)).Where(u => !rule.UnlessVoice || !voice.Contains(u)));
        var where = ev.VoiceChannelId is { } voiceChannel ? $"\nMeet in <#{voiceChannel}>." : "";
        await DirectAsync(ev, "direct", ev.ChannelId, direct.Select(u => (u, Headline(ev) + where)));

        var waiting = Plan(ev).Suggested.Count;
        if (due.Any(r => r.Audience == Audience.Going) && ev.SettledAtUtc is null && Yes(ev).Count > 0)
            await DirectAsync(ev, "lead", LeadChannel(ev, settings),
                [(ev.LeadUserId, $"{Headline(ev)}\nParties aren't settled yet ({waiting} without a party). Finish them and use `/party settle`.")]);
    }

    /// <summary>Tells people their party once it's settled, and about later moves.</summary>
    private async Task TellPartiesAsync(SanctuaryEvent ev, GuildSettings? settings)
    {
        if (ev.SettledAtUtc is null || ev.PartiesChangedAtUtc?.AddMinutes(Opt.PartyQuietMinutes) > Now) return;

        var messages = new List<(ulong, string)>();
        foreach (var s in ev.Signups)
        {
            var (party, slot) = IsPlaced(s) ? (s.PartyIndex, s.SlotIndex) : (null, null);
            if ((party, slot) == (s.ToldPartyIndex, s.ToldSlotIndex)) continue;
            (s.ToldPartyIndex, s.ToldSlotIndex) = (party, slot);
            if (s.Status != SignupStatus.SignedUp || !s.Member.IsRegistered) continue;
            messages.Add((UserId(s), $"{Headline(ev)}\n{Position(ev, s)}"));
        }
        if (messages.Count == 0) return;
        await db.SaveChangesAsync();
        await DirectAsync(ev, "party", ev.ChannelId, messages);
    }

    /// <summary>Asks the event's Lead, then all Leads, to place people who said Yes.</summary>
    private async Task AskLeadAsync(SanctuaryEvent ev, GuildSettings? settings)
    {
        if (ReminderSettingsService.InEffect(ev, settings).Preset == ReminderPreset.None) return;

        var waiting = Plan(ev).Suggested.Keys.Where(s => (ev.SettledAtUtc is null || s.SignedAtUtc > ev.SettledAtUtc)).ToList();
        if (waiting.Count == 0 || ev.PartiesChangedAtUtc > ev.LeadPingedAtUtc) ev.LeadPings = 0;
        if (waiting.Count == 0 || ev.LeadPings >= Opt.EventLeadPings + Opt.LeadRolePings)
        {
            await db.SaveChangesAsync();
            return;
        }

        var repeat = ev.StartsAtUtc - Now <= TimeSpan.FromDays(1) ? Opt.LeadPingRepeatLastDayMinutes : Opt.LeadPingRepeatMinutes;
        var next = waiting.Min(s => s.SignedAtUtc).AddMinutes(Opt.LeadPingAfterMinutes);
        foreach (var since in new[] { ev.LeadPingedAtUtc, ev.PartiesChangedAtUtc })
            if (since?.AddMinutes(repeat) > next) next = since.Value.AddMinutes(repeat);
        if (next > Now)
        {
            await db.SaveChangesAsync();
            return;
        }

        var roles = settings?.Roles.Where(r => r.Kind == RoleKind.Lead).Select(r => r.RoleId).ToArray() ?? [];
        var askAll = ev.LeadPings >= Opt.EventLeadPings && roles.Length > 0;
        ev.LeadPings++;
        ev.LeadPingedAtUtc = Now;
        await db.SaveChangesAsync();

        var text = $"{Headline(ev)}\n{waiting.Count} signed up without a party. Place them with `/party assign`, then use `/party settle`.";
        if (!askAll)
        {
            await DirectAsync(ev, "lead", LeadChannel(ev, settings), [(ev.LeadUserId, text)]);
            return;
        }
        var mentions = string.Join(" ", roles.Select(r => $"<@&{r}>"));
        await ReplaceAsync(ev, "lead", LeadChannel(ev, settings),
            [new Ping($"{mentions}\n{text}\n<@{ev.LeadUserId}> hasn't reacted. Anyone can take this event over.", [], roles)],
            new ComponentBuilder().WithButton("Take over", $"{TakeOverButton}:{ev.Id}", ButtonStyle.Primary).Build());
    }

    /// <summary>Tells the event's Lead once which places nobody who signed up fits.</summary>
    private async Task TellMissingAsync(SanctuaryEvent ev, GuildSettings? settings)
    {
        if (Opt.MissingSlotsHours <= 0 || ev.SettledAtUtc is not null) return;
        if (ReminderSettingsService.InEffect(ev, settings).Preset == ReminderPreset.None) return;

        var at = ev.StartsAtUtc.AddHours(-Opt.MissingSlotsHours);
        if (at > Now || at.AddMinutes(Opt.GraceMinutes) < Now || at < ev.CreatedAtUtc.AddMinutes(Opt.MinEventAgeMinutes)) return;
        if (await db.SentReminders.AnyAsync(s => s.EventId == ev.Id && s.Rule == MissingRule && s.DueAtUtc == at)) return;
        db.SentReminders.Add(new SentReminder { EventId = ev.Id, Rule = MissingRule, DueAtUtc = at });
        await db.SaveChangesAsync();

        var missing = Plan(ev).Missing;
        if (missing.Count == 0) return;
        var places = missing.GroupBy(x => x.Party).Select(g => $"{Layout[g.Key].Name}: {string.Join(", ", g.Select(x => Layout[x.Party].Slots[x.Slot]))}");
        await DirectAsync(ev, "missing", LeadChannel(ev, settings),
            [(ev.LeadUserId, $"{Headline(ev)}\nNobody who signed up fits these places:\n{string.Join("\n", places)}")]);
    }

    /// <summary>Reminders a Lead set up for single people. Ones that wait for an answer stop once there is one, the others skip people who said No.</summary>
    private async Task RemindPeopleAsync(SanctuaryEvent ev, GuildSettings? settings)
    {
        var all = await db.PersonalReminders.Where(r => r.GuildId == ev.GuildId && (r.EventId == ev.Id || r.EventId == null)).ToListAsync();
        foreach (var r in all)
        {
            var rule = new ReminderRule(Audience.Yes, TimeSpan.FromMinutes(r.BeforeMinutes), r.EveryMinutes is { } e ? TimeSpan.FromMinutes(e) : null, r.Dm, false);
            if (rule.DueAt(ev.StartsAtUtc, Now, TimeSpan.FromMinutes(Opt.GraceMinutes)) is not { } at) continue;
            if (at < ev.CreatedAtUtc.AddMinutes(r.Dm ? 0 : Opt.MinEventAgeMinutes)) continue;
            var key = $"person {r.Id}";
            if (await db.SentReminders.AnyAsync(s => s.EventId == ev.Id && s.Rule == key && s.DueAtUtc == at)) continue;

            var answer = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == r.UserId);
            var member = await db.Members.FirstOrDefaultAsync(m => m.GuildId == ev.GuildId && m.DiscordUserId == r.UserId);
            var wanted = member is { IsRegistered: true } && notifier.IsInServer(ev.GuildId, r.UserId)
                && (r.UntilAnswered ? answer is null && ev.Status == EventStatus.Open : answer?.Status != SignupStatus.Declined);
            db.SentReminders.Add(new SentReminder { EventId = ev.Id, Rule = key, DueAtUtc = at });
            await db.SaveChangesAsync();
            if (!wanted) continue;

            var text = Headline(ev) + (r.UntilAnswered ? "\nPlease click Yes or No on the event." : ev.VoiceChannelId is { } voice ? $"\nMeet in <#{voice}>." : "");
            if (r.Dm) await DirectAsync(ev, $"person-{r.UserId}", ev.ChannelId, [(r.UserId, text)]);
            else await ReplaceAsync(ev, $"person-{r.UserId}", ev.ChannelId, [new Ping($"<@{r.UserId}> {text}", [r.UserId], [])]);
        }
    }

    private RosterPlan Plan(SanctuaryEvent ev) => Roster.Plan(sanctuary.Value, ev);

    private Task<SanctuaryEvent> Load(int id) =>
        db.Events
            .Include(e => e.Signups).ThenInclude(s => s.Member)
            .Include(e => e.Signups).ThenInclude(s => s.Character)
            .FirstAsync(e => e.Id == id);

    private IReadOnlyList<ReminderRule> Rules(SanctuaryEvent ev, GuildSettings? settings)
    {
        var (preset, custom) = ReminderSettingsService.InEffect(ev, settings);
        if (preset == ReminderPreset.None) return [];
        return ReminderRules.Parse(preset == ReminderPreset.Custom ? custom : Opt.Default, Opt).Value ?? [];
    }

    private async Task<List<ulong>> AudienceAsync(SanctuaryEvent ev, Audience audience) => Present(ev, audience switch
    {
        Audience.NoReaction => ev.Status == EventStatus.Open ? await NeededAsync(ev) : [],
        Audience.Going when ev.SettledAtUtc is not null => Yes(ev).Where(IsPlaced).Select(UserId).ToList(),
        _ => Yes(ev).Except(Plan(ev).Waitlist).Select(UserId).ToList()
    });

    /// <summary>People who haven't answered and have a character that fits a place nobody who signed up fits.</summary>
    private async Task<List<ulong>> NeededAsync(SanctuaryEvent ev)
    {
        var missing = Plan(ev).Missing.Select(x => Layout[x.Party].Slots[x.Slot]).Distinct().ToList();
        return (await UnansweredAsync(ev))
            .Where(m => m.RegisteredByUserId is null && MemberService.Active(m).Any(c => missing.Any(slot => Roster.Fits(sanctuary.Value, slot, c.Class))))
            .Select(m => m.DiscordUserId).ToList();
    }

    private async Task<List<ulong>> NoReactionAsync(SanctuaryEvent ev) => (await UnansweredAsync(ev)).Select(m => m.DiscordUserId).ToList();

    private async Task<List<Member>> UnansweredAsync(SanctuaryEvent ev)
    {
        var answered = ev.Signups.Select(s => s.MemberId).ToHashSet();
        var registered = await db.Members.Include(m => m.Characters).Where(m => m.GuildId == ev.GuildId && m.IsRegistered).ToListAsync();
        return registered.Where(m => !answered.Contains(m.Id)).ToList();
    }

    private List<ulong> Present(SanctuaryEvent ev, List<ulong> users) => users.Where(u => notifier.IsInServer(ev.GuildId, u)).ToList();

    private static List<Signup> Yes(SanctuaryEvent ev) =>
        ev.Signups.Where(s => s.Status == SignupStatus.SignedUp && s.Member.IsRegistered).ToList();

    private bool IsPlaced(Signup s) => PartyService.IsPlaced(Layout, s);

    private static ulong UserId(Signup s) => s.Member.DiscordUserId;

    private static ulong LeadChannel(SanctuaryEvent ev, GuildSettings? settings) => settings?.LogChannelId ?? ev.ChannelId;

    private string Position(SanctuaryEvent ev, Signup s)
    {
        if (!IsPlaced(s)) return "You're no longer in a party. You're still signed up.";
        var party = Layout[s.PartyIndex!.Value];
        var others = Yes(ev)
            .Where(x => x != s && IsPlaced(x) && x.PartyIndex == s.PartyIndex)
            .OrderBy(x => x.SlotIndex)
            .Select(x => $"{party.Slots[x.SlotIndex!.Value]}: {x.Character.FullName} ({x.Character.Class})")
            .ToList();
        return $"You're in **{party.Name}** as **{party.Slots[s.SlotIndex!.Value]}** with {s.Character.FullName}."
             + (others.Count == 0 ? "" : $"\nWith you:\n{string.Join("\n", others)}");
    }

    private static string Headline(SanctuaryEvent ev) => $"**{ev.Sanctuary}** starts {Relative(ev.StartsAtUtc)} {EventBoard.Jump(ev)}";

    private static string Relative(DateTime utc) => $"<t:{Unix(utc)}:R>";
    private static string Full(DateTime utc) => $"<t:{Unix(utc)}:F>";
    private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    /// <summary>Sends private messages. Those who can't get one are pinged in the channel instead.</summary>
    private async Task DirectAsync(SanctuaryEvent ev, string kind, ulong fallbackChannel, IEnumerable<(ulong User, string Text)> messages)
    {
        var unreachable = new List<Ping>();
        foreach (var (user, text) in messages)
            if (!await notifier.DmAsync(user, text)) unreachable.Add(new Ping($"<@{user}> {text}", [user], []));
        if (unreachable.Count == 0) return;

        var grouped = unreachable.GroupBy(p => p.Text[p.Text.IndexOf('>')..]).SelectMany(g =>
            g.Count() == 1 ? [g.Single()] : Pings(g.Key[1..].Trim(), [("", g.SelectMany(p => p.Users).ToList())]));
        await ReplaceAsync(ev, kind, fallbackChannel, grouped.ToList());
    }

    private async Task ReplaceAsync(SanctuaryEvent ev, string kind, ulong channelId, IReadOnlyList<Ping> pings, MessageComponent? components = null)
    {
        var posted = await notifier.PostAsync(channelId, pings, components);
        if (posted.Count == 0) return;

        var old = await db.PingMessages.Where(p => p.EventId == ev.Id && p.Kind == kind).ToListAsync();
        db.PingMessages.RemoveRange(old);
        db.PingMessages.AddRange(posted.Select(id => new PingMessage { EventId = ev.Id, Kind = kind, ChannelId = channelId, MessageId = id }));
        await db.SaveChangesAsync();
        foreach (var message in old) await notifier.DeleteAsync(message.ChannelId, message.MessageId);
    }

    /// <summary>Writes the sections into as few messages as Discord's limits allow.</summary>
    private static List<Ping> Pings(string intro, List<(string Title, List<ulong> Users)> sections)
    {
        var pings = new List<Ping>();
        var text = intro;
        var users = new List<ulong>();
        foreach (var (title, people) in sections)
        {
            var heading = title.Length == 0 ? "\n" : $"\n{title}:";
            var started = false;
            foreach (var user in people)
            {
                var mention = $" <@{user}>";
                if (text.Length + heading.Length + mention.Length > DiscordMessageMax || users.Count == DiscordMentionsMax)
                {
                    pings.Add(new Ping(text, [.. users], []));
                    text = intro;
                    users.Clear();
                    started = false;
                }
                if (!started) text += heading;
                started = true;
                text += mention;
                if (!users.Contains(user)) users.Add(user);
            }
        }
        pings.Add(new Ping(text, [.. users], []));
        return pings;
    }
}
