using Discord.WebSocket;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

/// <summary>In-memory SQLite + services wired like the bot, without Discord.</summary>
public sealed class TestDb : IDisposable
{
    public const ulong Guild = 500, OtherGuild = 600;

    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    public BotDbContext Db { get; }
    public SanctuaryOptions Sanctuary { get; } = new()
    {
        Classes = ["Gladiator", "Cleric", "Chanter"],
        ClassIcons = new() { ["Cleric"] = "cleric-icon.png" },
        Parties =
        [
            new PartyTemplate { Name = "P1", Slots = ["Tank", "DPS", "DPS", "DPS (Chanter)", "Cleric"] },
            new PartyTemplate { Name = "P2", Slots = ["Tank", "DPS", "DPS", "DPS (Chanter)", "Cleric"] }
        ]
    };
    public ProfileOptions Profile { get; } = new() { CharacterNameMaxLength = 10, CombatPowerMax = 5000, GearScoreMax = 900 };
    public List<GameServer> Servers { get; } = [];
    public AuditLogOptions Audit { get; } = new() { Enabled = true, Verbose = true };

    public TestDb()
    {
        _conn.Open();
        Db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseSqlite(_conn).Options);
        Db.Database.Migrate();
    }

    public AuditLog AuditLog() => new(Db, new DiscordSocketClient(), Snap(Audit), NullLogger<AuditLog>.Instance);

    public GuildSettingsService Settings() => new(Db, AuditLog(), Snap(Audit), Snap(Events));

    public MemberService Members() => new(Db, AuditLog(), new GameServers(new StaticMonitor<List<GameServer>>(Servers)), Snap(Sanctuary), Snap(Profile));

    public EventOptions Events { get; } = new() { TimeZone = "Europe/Warsaw", DateTimeFormat = "yyyy-MM-dd HH:mm" };
    public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));

    public PartyService Parties() => new(Db, AuditLog(), Clock, Snap(Sanctuary));

    public ReminderOptions Reminder { get; } = new();

    public ReminderService Reminders(INotifier notifier) =>
        new(Db, AuditLog(), notifier, Clock, Snap(Sanctuary), Snap(Reminder), NullLogger<ReminderService>.Instance);

    public ReminderSettingsService ReminderSettings() => new(Db, AuditLog(), Snap(Reminder), Snap(Audit));

    public ClassIcons Icons => _icons ??= new ClassIcons(new StaticMonitor<SanctuaryOptions>(Sanctuary), NullLogger<ClassIcons>.Instance);
    private ClassIcons? _icons;

    public StalePosts Stale { get; } = new();

    public EventBoard Board() => new(Icons, Snap(Sanctuary));

    public ManagePanel Panel() => new(Icons, Snap(Sanctuary));

    public ReminderPanel ReminderMenus() => new(Snap(Reminder));

    public PeoplePicks Picks() => new(Clock, new StaticMonitor<ReminderOptions>(Reminder));

    public PostOptions PostOpt { get; } = new();
    public BackupFiles Files => new(Monitor(PostOpt), Clock, NullLogger<BackupFiles>.Instance);

    public EventPosts Posts(INotifier notifier) =>
        new(EventsSvc(), Board(), notifier, Stale, Files, Clock, Snap(PostOpt), NullLogger<EventPosts>.Instance);

    public PostSync Sync(INotifier notifier) => new(EventsSvc(), Posts(notifier), Stale, Files, notifier);

    public EventBackupService Backups(INotifier notifier) =>
        new(Db, EventsSvc(), Members(), AuditLog(), notifier, Clock, Snap(Sanctuary), Snap(Events), Snap(PostOpt), Snap(Reminder));

    public EventService EventsSvc() => new(Db, AuditLog(), Clock, Snap(Events));

    private static IOptionsSnapshot<T> Snap<T>(T value) where T : class => new StaticSnapshot<T>(value);

    private sealed class StaticSnapshot<T>(T value) : IOptionsSnapshot<T> where T : class
    {
        public T Value => value;
        public T Get(string? name) => value;
    }

    private sealed class StaticMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static IOptionsMonitor<T> Monitor<T>(T value) => new StaticMonitor<T>(value);

    public void Dispose()
    {
        Db.Dispose();
        _conn.Dispose();
    }
}
