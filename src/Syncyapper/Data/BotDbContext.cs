using Microsoft.EntityFrameworkCore;

namespace Syncyapper.Data;

public sealed class BotDbContext(DbContextOptions<BotDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();
    public DbSet<SanctuaryEvent> Events => Set<SanctuaryEvent>();
    public DbSet<Signup> Signups => Set<Signup>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Member>(e =>
        {
            e.HasIndex(m => m.DiscordUserId).IsUnique();
            e.Property(m => m.CharacterName).HasMaxLength(32);
            e.Property(m => m.Class).HasMaxLength(32);
        });

        b.Entity<SanctuaryEvent>(e =>
        {
            e.ToTable("Events");
            e.Property(x => x.Sanctuary).HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.Status).HasConversion<string>();
            e.HasIndex(x => x.StartsAtUtc);
        });

        b.Entity<Signup>(e =>
        {
            e.HasIndex(s => new { s.EventId, s.MemberId }).IsUnique();
            e.Property(s => s.Status).HasConversion<string>();
            e.HasOne(s => s.Event).WithMany(x => x.Signups).HasForeignKey(s => s.EventId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Member).WithMany(m => m.Signups).HasForeignKey(s => s.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.HasIndex(a => a.AtUtc);
            e.Property(a => a.Action).HasMaxLength(64);
        });
    }
}
