using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>An event with everything needed to rebuild it, as text.</summary>
public sealed record EventBackup(
    int Version, ulong GuildId, int EventId, string Sanctuary, DateTime StartsAtUtc, string? Note, EventStatus Status,
    bool ClosedAutomatically, DateTime? ReopenedAtUtc, ulong ChannelId, ulong? VoiceChannelId,
    ulong CreatedByUserId, ulong? TakenOverByUserId, DateTime CreatedAtUtc, DateTime? SettledAtUtc,
    ReminderPreset? Reminders, string? CustomReminders, List<SignupBackup> Signups);

public sealed record SignupBackup(
    ulong UserId, bool Registered, string Character, string? Server, string Class, int? CombatPower, int? GearScore,
    SignupStatus Answer, DateTime AnsweredAtUtc, int? Party, int? Slot);

public sealed class EventBackupService(
    BotDbContext db,
    EventService events,
    MemberService members,
    AuditLog audit,
    INotifier notifier,
    TimeProvider clock,
    IOptionsSnapshot<SanctuaryOptions> sanctuary,
    IOptionsSnapshot<EventOptions> eventOptions,
    IOptionsSnapshot<PostOptions> options,
    IOptionsSnapshot<ReminderOptions> reminderOptions)
{
    private const int CurrentVersion = 1;
    private const int DiscordTitleMax = 200;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ToText(SanctuaryEvent ev) => JsonSerializer.Serialize(new EventBackup(
        CurrentVersion, ev.GuildId, ev.Id, ev.Sanctuary, Utc(ev.StartsAtUtc), ev.Note, ev.Status,
        ev.ClosedAutomatically, Utc(ev.ReopenedAtUtc), ev.ChannelId, ev.VoiceChannelId,
        ev.CreatedByUserId, ev.TakenOverByUserId, Utc(ev.CreatedAtUtc), Utc(ev.SettledAtUtc),
        ev.Reminders, ev.CustomReminders,
        ev.Signups.OrderBy(s => s.SignedAtUtc).Select(s => new SignupBackup(
            s.Member.DiscordUserId, s.Member.IsRegistered, s.Character.Name, s.Character.ServerTag, s.Character.Class,
            s.Character.CombatPower, s.Character.GearScore, s.Status, Utc(s.SignedAtUtc), s.PartyIndex, s.SlotIndex)).ToList()), Json);

    /// <summary>
    /// Rebuilds an event from its text. An event that still exists is only overwritten with replace = true.
    /// Nobody is pinged about positions the text already had.
    /// </summary>
    public async Task<Result<SanctuaryEvent>> RestoreAsync(ulong guildId, ulong leadId, string text, bool replace, ulong? channelId = null)
    {
        EventBackup? b;
        try
        {
            b = JsonSerializer.Deserialize<EventBackup>(text, Json);
        }
        catch (JsonException ex)
        {
            return Fail($"I can't read that file (line {ex.LineNumber + 1}). Use a file from `/event backup`.");
        }
        if (Check(b, guildId) is { } error) return Fail(error);

        var ev = await events.GetAsync(guildId, b!.EventId);
        if (ev is not null && !replace)
            return Fail($"Event #{ev.Id} still exists. To put back its post use `/event repost`. To overwrite it with this file use `replace: True`.");

        await using var transaction = await db.Database.BeginTransactionAsync();
        if (ev is null) db.Events.Add(ev = new SanctuaryEvent { GuildId = guildId });

        (ev.Sanctuary, ev.StartsAtUtc, ev.Note, ev.Status) = (b.Sanctuary.Trim(), ToUtc(b.StartsAtUtc), b.Note, b.Status);
        (ev.ClosedAutomatically, ev.ReopenedAtUtc, ev.CreatedAtUtc) = (b.ClosedAutomatically, ToUtc(b.ReopenedAtUtc), ToUtc(b.CreatedAtUtc));
        (ev.VoiceChannelId, ev.SettledAtUtc, ev.PartiesChangedAtUtc) = (b.VoiceChannelId, ToUtc(b.SettledAtUtc), ToUtc(b.SettledAtUtc));
        (ev.Reminders, ev.CustomReminders) = (b.Reminders, b.CustomReminders);
        ev.CreatedByUserId = notifier.IsInServer(guildId, b.CreatedByUserId) ? b.CreatedByUserId : leadId;
        ev.TakenOverByUserId = b.TakenOverByUserId is { } taken && notifier.IsInServer(guildId, taken) ? taken : null;
        ev.LeadPingedAtUtc = clock.GetUtcNow().UtcDateTime;
        if (ev.MessageId == 0) ev.ChannelId = channelId ?? b.ChannelId;

        ev.Signups.Clear();
        await db.SaveChangesAsync();
        foreach (var s in b.Signups.Where(s => notifier.IsInServer(guildId, s.UserId)))
        {
            var member = await MemberAsync(guildId, s);
            ev.Signups.Add(new Signup
            {
                Member = member,
                Character = await CharacterAsync(member, s),
                Status = s.Answer,
                SignedAtUtc = ToUtc(s.AnsweredAtUtc),
                PartyIndex = s.Party,
                SlotIndex = s.Slot,
                ToldPartyIndex = s.Party,
                ToldSlotIndex = s.Slot
            });
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        var missing = b.Signups.Count - ev.Signups.Count;
        await audit.BasicAsync(guildId, leadId, "event-restore", eventId: ev.Id,
            details: $"{ev.Sanctuary} @ {ev.StartsAtUtc:u}, {ev.Signups.Count} answers" + (missing > 0 ? $", {missing} left the server" : ""));
        return Result<SanctuaryEvent>.Success(ev);
    }

    private string? Check(EventBackup? b, ulong guildId)
    {
        if (b is not { Version: CurrentVersion, Signups: not null, Sanctuary: not null }) return "That file isn't an event backup this version can read.";
        if (b.Signups.Any(s => s is null || string.IsNullOrWhiteSpace(s.Character) || s.Class is null)) return "Someone in that file has no character or class.";
        if (b.GuildId != guildId) return "That backup is from another server.";
        if (b.Sanctuary.Trim().Length is 0 or > DiscordTitleMax) return "The sanctuary name in that file is empty or too long.";
        if (b.Note?.Length > eventOptions.Value.NoteMaxLength) return "The note in that file is too long.";
        if (b.Signups.Count > options.Value.RestoreMaxSignups) return $"That file has more than {options.Value.RestoreMaxSignups} answers.";
        if (b.Signups.GroupBy(s => s.UserId).Any(g => g.Count() > 1)) return "Someone is in that file twice.";
        if (!Enum.IsDefined(b.Status) || b.Signups.Any(s => !Enum.IsDefined(s.Answer))) return "That file has an unknown status or answer.";
        if (b.CustomReminders is not null && ReminderRules.Parse(b.CustomReminders, reminderOptions.Value) is { Ok: false } bad) return bad.Error;

        var placed = b.Signups.Where(s => s.Party is not null || s.Slot is not null).ToList();
        if (placed.Any(s => !PartyService.IsPlaced(sanctuary.Value.Parties, new Signup { PartyIndex = s.Party, SlotIndex = s.Slot })
                            || s.Answer == SignupStatus.Declined)
            || placed.GroupBy(s => (s.Party, s.Slot)).Any(g => g.Count() > 1))
            return "The party places in that file don't fit: a place doesn't exist, is taken twice or belongs to someone who said No.";

        return b.Signups.Select(s => members.Check(Profile(s))).FirstOrDefault(e => e is not null);
    }

    private static ProfileInput Profile(SignupBackup s) => new(s.Character, s.Class, s.CombatPower, s.GearScore, s.Server);

    private async Task<Member> MemberAsync(ulong guildId, SignupBackup s)
    {
        if (await members.FindAsync(guildId, s.UserId) is { } known) return known;
        var now = clock.GetUtcNow().UtcDateTime;
        var member = new Member { GuildId = guildId, DiscordUserId = s.UserId, IsRegistered = s.Registered, RegisteredAtUtc = now, UpdatedAtUtc = now };
        db.Members.Add(member);
        return member;
    }

    private async Task<Character> CharacterAsync(Member member, SignupBackup s)
    {
        var known = member.Characters.Where(c => string.Equals(c.Name, s.Character, StringComparison.OrdinalIgnoreCase) && c.ServerTag == s.Server)
            .OrderBy(c => c.IsRemoved).FirstOrDefault();
        if (known is not null) return known;

        var active = MemberService.Active(member);
        var character = new Character
        {
            Name = s.Character,
            ServerTag = s.Server,
            Class = members.MatchClass(s.Class)!,
            CombatPower = s.CombatPower,
            GearScore = s.GearScore,
            IsDefault = active.Count == 0,
            IsRemoved = active.Count >= members.MaxCharacters,
            UpdatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        member.Characters.Add(character);
        await db.SaveChangesAsync();
        return character;
    }

    private static Result<SanctuaryEvent> Fail(string error) => Result<SanctuaryEvent>.Fail(error);
    private static DateTime ToUtc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : Utc(t);
    private static DateTime? ToUtc(DateTime? t) => t is { } x ? ToUtc(x) : null;
    private static DateTime Utc(DateTime t) => DateTime.SpecifyKind(t, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? t) => t is { } x ? Utc(x) : null;
}

/// <summary>Keeps a text copy of every event next to the database, updated whenever its post is.</summary>
public sealed class BackupFiles(IOptionsMonitor<PostOptions> options, TimeProvider clock, ILogger<BackupFiles> logger)
{
    private string Folder => Path.GetFullPath(options.CurrentValue.BackupFolder);

    public async Task WriteAsync(SanctuaryEvent ev)
    {
        if (options.CurrentValue.BackupFolder.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{ev.GuildId}-event-{ev.Id}.txt");
            await File.WriteAllTextAsync(path + ".new", EventBackupService.ToText(ev));
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Backup of event {Event} not written: {Reason}", ev.Id, ex.Message);
        }
    }

    public void DeleteOld()
    {
        if (options.CurrentValue.BackupFolder.Length == 0 || !Directory.Exists(Folder)) return;
        var limit = clock.GetUtcNow().UtcDateTime.AddDays(-options.CurrentValue.BackupDays);
        foreach (var file in Directory.EnumerateFiles(Folder, "*-event-*.txt").Where(f => File.GetLastWriteTimeUtc(f) < limit))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException ex)
            {
                logger.LogDebug("Old backup not deleted: {Reason}", ex.Message);
            }
        }
    }
}
