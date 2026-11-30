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

        var parsed = ParseTime(startsAt);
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

    public async Task SetMessageAsync(SanctuaryEvent ev, ulong messageId)
    {
        ev.MessageId = messageId;
        await db.SaveChangesAsync();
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
        if (signup is null)
        {
            ev.Signups.Add(new Signup { Member = member, Character = picked ?? fallback, Status = status, SignedAtUtc = clock.GetUtcNow().UtcDateTime });
        }
        else
        {
            var character = picked ?? (signup.Character.IsRemoved ? fallback : signup.Character);
            if (signup.Status == status && signup.Character == character) return AlreadyAnswered(status);
            if (signup.PartyIndex is not null && (character.Class != signup.Character.Class || status == SignupStatus.Declined))
            {
                signup.PartyIndex = null;
                signup.SlotIndex = null;
                ev.PartiesChangedAtUtc = clock.GetUtcNow().UtcDateTime;
            }
            signup.Character = character;
            signup.Status = status;
            signup.SignedAtUtc = clock.GetUtcNow().UtcDateTime;
        }
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, userId, $"signup-{status.ToString().ToLowerInvariant()}", eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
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
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, $"event-{status.ToString().ToLowerInvariant()}", eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    private static readonly Regex DiscordTimestamp = new(@"<t:(-?\d+)(?::[a-zA-Z])?>", RegexOptions.Compiled);
    private static readonly Regex UnixSeconds = new(@"^\d{9,11}$", RegexOptions.Compiled);

    /// <summary>
    /// Accepts a Discord timestamp (&lt;t:unix:style&gt;), raw unix seconds, or text in Events:DateTimeFormat
    /// interpreted in Events:TimeZone. Returns UTC.
    /// </summary>
    public Result<DateTime> ParseTime(string input)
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
        return ParseLocalTime(input);
    }

    /// <summary>Parses a time typed in the configured zone/format into UTC.</summary>
    public Result<DateTime> ParseLocalTime(string input)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(Opt.TimeZone); }
        catch (TimeZoneNotFoundException) { return Result<DateTime>.Fail($"Configured time zone `{Opt.TimeZone}` is unknown. Fix Events:TimeZone."); }

        if (!DateTime.TryParseExact(input.Trim(), Opt.DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return Result<DateTime>.Fail(
                $"Use a Discord timestamp like `<t:{clock.GetUtcNow().AddDays(1).ToUnixTimeSeconds()}:F>`, unix seconds, " +
                $"or `{Opt.DateTimeFormat}` in {Opt.TimeZone}, e.g. `{clock.GetUtcNow().AddDays(1).ToString(Opt.DateTimeFormat, CultureInfo.InvariantCulture)}`.");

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
