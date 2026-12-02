using Microsoft.EntityFrameworkCore;

namespace Syncyapper.Data;

public sealed class BotDbContext(DbContextOptions<BotDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Character> Characters => Set<Character>();
    public DbSet<SanctuaryEvent> Events => Set<SanctuaryEvent>();
    public DbSet<Signup> Signups => Set<Signup>();
    public DbSet<GuildSettings> GuildSettings => Set<GuildSettings>();
    public DbSet<SentReminder> SentReminders => Set<SentReminder>();
    public DbSet<PersonalReminder> PersonalReminders => Set<PersonalReminder>();
    public DbSet<PingMessage> PingMessages => Set<PingMessage>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Member>(e =>
        {
            e.HasIndex(m => new { m.GuildId, m.DiscordUserId }).IsUnique();
        });

        b.Entity<Character>(e =>
        {
            e.HasOne(c => c.Member).WithMany(m => m.Characters).HasForeignKey(c => c.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SanctuaryEvent>(e =>
        {
            e.ToTable("Events");
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.PostStyle).HasConversion<string>().HasDefaultValue(PostStyle.V1);
            e.Property(x => x.Reminders).HasConversion<string>();
            e.HasIndex(x => new { x.GuildId, x.StartsAtUtc });
        });

        b.Entity<Signup>(e =>
        {
            e.HasIndex(s => new { s.EventId, s.MemberId }).IsUnique();
            e.Property(s => s.Status).HasConversion<string>();
            e.HasOne(s => s.Event).WithMany(x => x.Signups).HasForeignKey(s => s.EventId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Member).WithMany(m => m.Signups).HasForeignKey(s => s.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Character).WithMany().HasForeignKey(s => s.CharacterId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<GuildSettings>(e =>
        {
            e.HasKey(g => g.GuildId);
            e.Property(g => g.GuildId).ValueGeneratedNever();
            e.Property(g => g.Logging).HasConversion<string>();
            e.Property(g => g.Reminders).HasConversion<string>().HasDefaultValue(ReminderPreset.Default);
            e.HasMany(g => g.Roles).WithOne().HasForeignKey(r => r.GuildId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<GuildRole>(e =>
        {
            e.ToTable("GuildRoles");
            e.HasKey(r => new { r.GuildId, r.RoleId, r.Kind });
            e.Property(r => r.Kind).HasConversion<string>();
        });

        b.Entity<SentReminder>(e =>
        {
            e.HasKey(s => new { s.EventId, s.Rule, s.DueAtUtc });
            e.HasOne<SanctuaryEvent>().WithMany().HasForeignKey(s => s.EventId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PersonalReminder>(e =>
        {
            e.HasIndex(r => new { r.GuildId, r.UserId });
            e.HasOne<SanctuaryEvent>().WithMany().HasForeignKey(r => r.EventId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PingMessage>(e =>
        {
            e.HasOne<SanctuaryEvent>().WithMany().HasForeignKey(p => p.EventId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.HasIndex(a => new { a.GuildId, a.AtUtc });
        });
    }
}
