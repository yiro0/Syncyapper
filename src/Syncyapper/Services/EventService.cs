using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public sealed class EventService(
    BotDbContext db,
    AuditLog audit,
    TimeProvider clock,
    IOptionsSnapshot<EventOptions> options)
{
    private EventOptions Opt => options.Value;

    public Task<SanctuaryEvent?> GetAsync(ulong guildId, int eventId) =>
        db.Events
            .Include(e => e.Signups).ThenInclude(s => s.Member)
            .Include(e => e.Signups).ThenInclude(s => s.Character)
            .FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == eventId);

    public Task<List<SanctuaryEvent>> ListOpenAsync(ulong guildId) =>
        db.Events
            .Include(e => e.Signups)
            .Where(e => e.GuildId == guildId && e.Status == EventStatus.Open)
            .OrderBy(e => e.StartsAtUtc)
            .ToListAsync();

    /// <summary>Events a Lead may still work on: open and closed ones, next first, then recently started ones.</summary>
    public async Task<List<SanctuaryEvent>> ListManagedAsync(ulong guildId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return (await RecentAsync(guildId, EventStatus.Open, EventStatus.Closed))
            .OrderBy(e => e.StartsAtUtc <= now)
            .ThenBy(e => e.StartsAtUtc > now ? e.StartsAtUtc - now : now - e.StartsAtUtc)
            .ToList();
    }

    public async Task<List<SanctuaryEvent>> ListReopenableAsync(ulong guildId) =>
        (await RecentAsync(guildId, EventStatus.Closed, EventStatus.Cancelled)).OrderBy(e => e.StartsAtUtc).ToList();

    private Task<List<SanctuaryEvent>> RecentAsync(ulong guildId, params EventStatus[] statuses)
    {
        var from = clock.GetUtcNow().UtcDateTime.AddDays(-Opt.ManageDaysAfterStart);
        return db.Events
            .Include(e => e.Signups)
            .Where(e => e.GuildId == guildId && statuses.Contains(e.Status) && e.StartsAtUtc >= from)
            .ToListAsync();
    }

    public async Task<Result<SanctuaryEvent>> CreateAsync(ulong guildId, ulong leadId, string sanctuary, string startsAt, string? note, ulong channelId, ulong? voiceChannelId = null)
    {
        sanctuary = sanctuary.Trim();
        if (sanctuary.Length == 0)
            return Result<SanctuaryEvent>.Fail("Sanctuary name is required.");

        var known = Opt.Sanctuaries.FirstOrDefault(s => string.Equals(s, sanctuary, StringComparison.OrdinalIgnoreCase));
        if (known is not null) sanctuary = known;
        else if (Opt.RestrictToKnownSanctuaries)
            return Result<SanctuaryEvent>.Fail($"Unknown sanctuary `{sanctuary}`. Known: {string.Join(", ", Opt.Sanctuaries)}.");

        if (note is { Length: > 0 } && note.Length > Opt.NoteMaxLength)
            return Result<SanctuaryEvent>.Fail($"Note can be at most {Opt.NoteMaxLength} characters.");

        var parsed = ParseTime(startsAt, await TimeZoneAsync(guildId));
        if (!parsed.Ok) return Result<SanctuaryEvent>.Fail(parsed.Error!);
        if (parsed.Value <= clock.GetUtcNow().UtcDateTime)
            return Result<SanctuaryEvent>.Fail("The event time is in the past.");

        var ev = new SanctuaryEvent
        {
            GuildId = guildId,
            Sanctuary = sanctuary,
            StartsAtUtc = parsed.Value,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            ChannelId = channelId,
            VoiceChannelId = voiceChannelId,
            CreatedByUserId = leadId,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        db.Events.Add(ev);
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, leadId, "event-create", eventId: ev.Id, details: $"{ev.Sanctuary} @ {ev.StartsAtUtc:u}");
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>The event as it is in the database right now, for reading only.</summary>
    /// <summary>Events that haven't started yet with this character on their list, so their posts can show its new details.</summary>
    public async Task<List<int>> UpcomingWithAsync(int characterId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Signups
            .Where(s => s.CharacterId == characterId && s.Event.Status != EventStatus.Cancelled && s.Event.StartsAtUtc > now)
            .Select(s => s.EventId).Distinct().ToListAsync();
    }

    public Task<SanctuaryEvent?> GetFreshAsync(int eventId) =>
        db.Events.AsNoTrackingWithIdentityResolution()
            .Include(e => e.Signups).ThenInclude(s => s.Member)
            .Include(e => e.Signups).ThenInclude(s => s.Character)
            .FirstOrDefaultAsync(e => e.Id == eventId);

    /// <summary>Remembers where the event's post is.</summary>
    public async Task SetPostAsync(int eventId, ulong channelId, ulong messageId, PostStyle style)
    {
        if (await db.Events.FirstOrDefaultAsync(e => e.Id == eventId) is not { } ev) return;
        (ev.ChannelId, ev.MessageId, ev.PostStyle) = (channelId, messageId, style);
        await db.SaveChangesAsync();
    }

    /// <summary>Deletes a new event whose post couldn't be sent, so nobody picks it by mistake.</summary>
    public async Task DiscardAsync(SanctuaryEvent ev, ulong leadId)
    {
        db.Events.Remove(ev);
        await db.SaveChangesAsync();
        await audit.BasicAsync(ev.GuildId, leadId, "event-discarded", eventId: ev.Id, details: "the post couldn't be sent");
    }

    /// <summary>Events of all servers with a post worth keeping up to date, cancelled ones included.</summary>
    public Task<List<SanctuaryEvent>> ListPostedAsync()
    {
        var from = clock.GetUtcNow().UtcDateTime.AddDays(-Opt.ManageDaysAfterStart);
        return db.Events.AsNoTracking().Where(e => e.MessageId != 0 && e.StartsAtUtc >= from).ToListAsync();
    }

    /// <summary>Sets the user's answer. It stays until the other answer is given.</summary>
    public async Task<Result<SanctuaryEvent>> RespondAsync(ulong guildId, int eventId, ulong userId, SignupStatus status, int? characterId = null)
    {
        var allowed = await FindForAnswerAsync(guildId, eventId, userId);
        if (!allowed.Ok) return Result<SanctuaryEvent>.Fail(allowed.Error!);
        var (ev, member) = allowed.Value;

        var characters = MemberService.Active(member);
        var fallback = characters.FirstOrDefault(c => c.IsDefault);
        var picked = characterId is { } id ? characters.FirstOrDefault(c => c.Id == id) : null;
        if (fallback is null || (characterId is not null && picked is null))
            return Result<SanctuaryEvent>.Fail("That isn't one of your characters. Pick one from the list.");

        var signup = ev.Signups.FirstOrDefault(s => s.MemberId == member.Id);
        var character = picked ?? (signup is null or { Character.IsRemoved: true } ? fallback : signup.Character);
        if (signup?.Status == status && signup.Character == character) return AlreadyAnswered(status);
        SetAnswer(ev, member, signup, status, character);
        member.RegisteredByUserId = null;
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, userId, $"signup-{status.ToString().ToLowerInvariant()}", eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>A Lead signs someone up, also when sign-ups are closed.</summary>
    public async Task<Result<SanctuaryEvent>> AddAsync(ulong guildId, int eventId, ulong leadId, ulong userId, int? characterId, bool evenIfNo)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<SanctuaryEvent>.Fail("That event is cancelled.");

        var member = await db.Members.Include(m => m.Characters).FirstOrDefaultAsync(m => m.GuildId == guildId && m.DiscordUserId == userId);
        if (member is not { IsRegistered: true }) return Result<SanctuaryEvent>.Fail("They aren't registered. Use `/lead register` to register them and sign them up.");

        var signup = ev.Signups.FirstOrDefault(s => s.MemberId == member.Id);
        if (signup is { Status: SignupStatus.SignedUp }) return Result<SanctuaryEvent>.Fail("They're already signed up.");
        if (signup is not null && !evenIfNo)
            return Result<SanctuaryEvent>.Fail("They answered **No**. Use `even_if_no` if they changed their mind.");

        var character = MemberService.Active(member).FirstOrDefault(c => characterId is { } id ? c.Id == id : c.IsDefault);
        if (character is null) return Result<SanctuaryEvent>.Fail("That isn't one of their characters.");

        SetAnswer(ev, member, signup, SignupStatus.SignedUp, character);
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "event-add", userId, ev.Id, character.FullName);
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>A Lead picks which character someone brings, also when sign-ups are closed. Another class takes them out of their party.</summary>
    public async Task<Result<SanctuaryEvent>> SetCharacterAsync(ulong guildId, int eventId, ulong leadId, ulong userId, int characterId)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<SanctuaryEvent>.Fail("That event is cancelled.");
        var signup = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == userId && s.Member.IsRegistered);
        if (signup is not { Status: SignupStatus.SignedUp }) return Result<SanctuaryEvent>.Fail("They aren't signed up for this event.");

        var member = await db.Members.Include(m => m.Characters).FirstAsync(m => m.Id == signup.MemberId);
        var character = MemberService.Active(member).FirstOrDefault(c => c.Id == characterId);
        if (character is null) return Result<SanctuaryEvent>.Fail("That isn't one of their characters.");
        if (character.Id == signup.CharacterId) return Result<SanctuaryEvent>.Fail($"They already bring **{character.FullName}**.");

        if (signup.PartyIndex is not null && character.Class != signup.Character.Class)
        {
            signup.PartyIndex = null;
            signup.SlotIndex = null;
            ev.PartiesChangedAtUtc = clock.GetUtcNow().UtcDateTime;
        }
        signup.Character = character;
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "event-character", userId, ev.Id, character.FullName);
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>A Lead takes someone off. They count as No, so they aren't reminded.</summary>
    public async Task<Result<SanctuaryEvent>> RemoveAsync(ulong guildId, int eventId, ulong leadId, ulong userId)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");

        var signup = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == userId);
        if (signup is not { Status: SignupStatus.SignedUp }) return Result<SanctuaryEvent>.Fail("They aren't signed up.");

        SetAnswer(ev, signup.Member, signup, SignupStatus.Declined, signup.Character);
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "event-remove", userId, ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    private void SetAnswer(SanctuaryEvent ev, Member member, Signup? signup, SignupStatus status, Character character)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (signup is null)
        {
            ev.Signups.Add(new Signup { Member = member, Character = character, Status = status, SignedAtUtc = now });
            return;
        }
        if (signup.PartyIndex is not null && (character.Class != signup.Character.Class || status == SignupStatus.Declined))
        {
            signup.PartyIndex = null;
            signup.SlotIndex = null;
            ev.PartiesChangedAtUtc = now;
        }
        signup.Character = character;
        signup.Status = status;
        signup.SignedAtUtc = now;
    }

    /// <summary>Moves an event to a new time, keeping answers and parties. Same time = nothing changes.</summary>
    public async Task<Result<SanctuaryEvent>> RescheduleAsync(ulong guildId, int eventId, ulong leadId, string startsAt)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<SanctuaryEvent>.Fail("That event is cancelled.");

        var parsed = ParseTime(startsAt, await TimeZoneAsync(guildId));
        if (!parsed.Ok) return Result<SanctuaryEvent>.Fail(parsed.Error!);
        if (parsed.Value <= clock.GetUtcNow().UtcDateTime) return Result<SanctuaryEvent>.Fail("The new time is in the past.");
        if (parsed.Value == ev.StartsAtUtc) return Result<SanctuaryEvent>.Success(ev);

        var before = ev.StartsAtUtc;
        ev.StartsAtUtc = parsed.Value;
        if (ev.ClosedAutomatically)
        {
            ev.Status = EventStatus.Open;
            ev.ClosedAutomatically = false;
        }
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "event-reschedule", eventId: ev.Id, details: $"{before:u} → {ev.StartsAtUtc:u}");
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>Closes members' sign-ups of events that reached their closing time. Returns the ones closed now.</summary>
    public async Task<List<SanctuaryEvent>> CloseDueAsync(Func<ulong, bool> serves, ulong botId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var minutes = await db.GuildSettings.ToDictionaryAsync(g => g.GuildId, g => g.CloseMinutesBefore);
        var open = await db.Events.Where(e => e.Status == EventStatus.Open).Select(e => new { e.Id, e.GuildId, e.StartsAtUtc, e.ReopenedAtUtc }).ToListAsync();

        var closed = new List<SanctuaryEvent>();
        foreach (var e in open.Where(e => serves(e.GuildId)))
        {
            var closesAt = e.StartsAtUtc.AddMinutes(-(minutes.GetValueOrDefault(e.GuildId) ?? Opt.CloseMinutesBefore));
            if (closesAt > now || e.ReopenedAtUtc >= closesAt) continue;

            var ev = (await GetAsync(e.GuildId, e.Id))!;
            ev.Status = EventStatus.Closed;
            ev.ClosedAutomatically = true;
            await db.SaveChangesAsync();
            await audit.BasicAsync(ev.GuildId, botId, "event-closed", eventId: ev.Id);
            closed.Add(ev);
        }
        return closed;
    }

    /// <summary>Whether the user could give this answer now, without giving it.</summary>
    public async Task<Result<SanctuaryEvent>> CheckAnswerAsync(ulong guildId, int eventId, ulong userId, SignupStatus status)
    {
        var allowed = await FindForAnswerAsync(guildId, eventId, userId);
        if (!allowed.Ok) return Result<SanctuaryEvent>.Fail(allowed.Error!);
        var (ev, member) = allowed.Value;
        return ev.Signups.Any(s => s.MemberId == member.Id && s.Status == status)
            ? AlreadyAnswered(status)
            : Result<SanctuaryEvent>.Success(ev);
    }

    private async Task<Result<(SanctuaryEvent Event, Member Member)>> FindForAnswerAsync(ulong guildId, int eventId, ulong userId)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<(SanctuaryEvent, Member)>.Fail("That event doesn't exist anymore.");
        if (ev.Status != EventStatus.Open) return Result<(SanctuaryEvent, Member)>.Fail("Sign ups for this event are closed.");

        var member = await db.Members.Include(m => m.Characters).FirstOrDefaultAsync(m => m.GuildId == guildId && m.DiscordUserId == userId);
        return member is { IsRegistered: true }
            ? Result<(SanctuaryEvent, Member)>.Success((ev, member))
            : Result<(SanctuaryEvent, Member)>.Fail("You need to `/register` before signing up.");
    }

    private static Result<SanctuaryEvent> AlreadyAnswered(SignupStatus status) =>
        Result<SanctuaryEvent>.Fail($"Your answer is already **{Label(status)}**.");

    /// <summary>Changes which character a signed-up user brings, keeping their answer.</summary>
    public async Task<Result<SanctuaryEvent>> SwitchCharacterAsync(ulong guildId, int eventId, ulong userId, int characterId)
    {
        var ev = await GetAsync(guildId, eventId);
        var signup = ev?.Signups.FirstOrDefault(s => s.Member.DiscordUserId == userId);
        return signup is null or { Status: SignupStatus.Declined }
            ? Result<SanctuaryEvent>.Fail("You're not signed up for this event.")
            : await RespondAsync(guildId, eventId, userId, signup.Status, characterId);
    }

    /// <summary>Makes the user the event's Lead, so Lead pings go to them.</summary>
    public async Task<Result<SanctuaryEvent>> TakeOverAsync(ulong guildId, int eventId, ulong leadId)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<SanctuaryEvent>.Fail("That event is cancelled.");
        if (ev.LeadUserId == leadId) return Result<SanctuaryEvent>.Fail("You already lead this event.");

        var before = ev.LeadUserId;
        ev.TakenOverByUserId = leadId;
        ev.LeadPings = 0;
        ev.LeadPingedAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "event-takeover", targetId: before, eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    public Task<Result<SanctuaryEvent>> CloseAsync(ulong guildId, int eventId, ulong leadId) => SetStatusAsync(guildId, eventId, leadId, EventStatus.Closed);
    public Task<Result<SanctuaryEvent>> CancelAsync(ulong guildId, int eventId, ulong leadId) => SetStatusAsync(guildId, eventId, leadId, EventStatus.Cancelled);
    public Task<Result<SanctuaryEvent>> ReopenAsync(ulong guildId, int eventId, ulong leadId) => SetStatusAsync(guildId, eventId, leadId, EventStatus.Open);

    private async Task<Result<SanctuaryEvent>> SetStatusAsync(ulong guildId, int eventId, ulong leadId, EventStatus status)
    {
        var ev = await GetAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");
        if (ev.Status == status) return Result<SanctuaryEvent>.Fail($"Event is already {status.ToString().ToLowerInvariant()}.");

        ev.Status = status;
        ev.ClosedAutomatically = false;
        if (status == EventStatus.Open) ev.ReopenedAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, $"event-{status.ToString().ToLowerInvariant()}", eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    private static readonly Regex DiscordTimestamp = new(@"<t:(-?\d+)(?::[a-zA-Z])?>", RegexOptions.Compiled);
    private static readonly Regex UnixSeconds = new(@"^\d{9,11}$", RegexOptions.Compiled);

    /// <summary>
    /// Accepts a Discord timestamp (&lt;t:unix:style&gt;), raw unix seconds, or text in Events:DateTimeFormat
    /// interpreted in the given time zone. Returns UTC.
    /// </summary>
    private Result<DateTime> ParseTime(string input, string timeZone)
    {
        input = input.Trim();
        var m = DiscordTimestamp.Match(input);
        var unixText = m.Success ? m.Groups[1].Value : UnixSeconds.IsMatch(input) ? input : null;
        if (unixText is not null)
        {
            return long.TryParse(unixText, out var unix) && unix is >= 0 and <= 253402300799
                ? Result<DateTime>.Success(DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime)
                : Result<DateTime>.Fail("That timestamp is out of range.");
        }
        return ParseLocalTime(input, timeZone);
    }

    /// <summary>The time zone this server's Leads type times in.</summary>
    public async Task<string> TimeZoneAsync(ulong guildId) =>
        await db.GuildSettings.Where(g => g.GuildId == guildId).Select(g => g.TimeZone).FirstOrDefaultAsync() ?? Opt.TimeZone;

    /// <summary>A time as a Lead would type it in this server's time zone, or unix seconds if the zone is unknown.</summary>
    public async Task<string> LocalTimeAsync(ulong guildId, DateTime utc)
    {
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(await TimeZoneAsync(guildId));
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString(Opt.DateTimeFormat, CultureInfo.InvariantCulture);
        }
        catch (TimeZoneNotFoundException)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Parses a time typed in that zone and the configured format into UTC.</summary>
    private Result<DateTime> ParseLocalTime(string input, string timeZone)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone); }
        catch (TimeZoneNotFoundException) { return Result<DateTime>.Fail($"Time zone `{timeZone}` is unknown. An admin can set one with `/setup time_zone`."); }

        if (!DateTime.TryParseExact(input.Trim(), Opt.DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return Result<DateTime>.Fail(
                $"Use a Discord timestamp like `<t:{clock.GetUtcNow().AddDays(1).ToUnixTimeSeconds()}:F>`, unix seconds, " +
                $"or `{Opt.DateTimeFormat}` in {timeZone}, e.g. `{clock.GetUtcNow().AddDays(1).ToString(Opt.DateTimeFormat, CultureInfo.InvariantCulture)}`.");

        if (zone.IsInvalidTime(local))
            return Result<DateTime>.Fail("That time doesn't exist in this time zone (clock change).");

        return Result<DateTime>.Success(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone));
    }

    public static string Label(SignupStatus s) => s switch
    {
        SignupStatus.SignedUp => "Yes",
        SignupStatus.Declined => "No",
        _ => s.ToString()
    };
}
