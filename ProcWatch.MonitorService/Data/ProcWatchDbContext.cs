using Microsoft.EntityFrameworkCore;
using ProcWatch.MonitorService.Data.Entities;

namespace ProcWatch.MonitorService.Data;

public class ProcWatchDbContext : DbContext
{
    public ProcWatchDbContext(DbContextOptions<ProcWatchDbContext> options) : base(options)
    {
    }

    public DbSet<MonitoredSession> MonitoredSessions { get; set; }
    public DbSet<ProcessInstance> ProcessInstances { get; set; }
    public DbSet<EventRecord> EventRecords { get; set; }
    public DbSet<StatsSample> StatsSamples { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // MonitoredSession
        modelBuilder.Entity<MonitoredSession>(entity =>
        {
            entity.HasKey(e => e.SessionId);
            entity.Property(e => e.StartTime).IsRequired();
            entity.Property(e => e.TargetPid).IsRequired();
            entity.Property(e => e.IncludeChildren).IsRequired();
        });

        // ProcessInstance
        modelBuilder.Entity<ProcessInstance>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.SessionId, e.Pid });
            entity.Property(e => e.Pid).IsRequired();
            entity.Property(e => e.StartTime).IsRequired();

            entity.HasOne(e => e.Session)
                .WithMany(s => s.ProcessInstances)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // EventRecord
        modelBuilder.Entity<EventRecord>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.SessionId, e.Timestamp });
            entity.HasIndex(e => new { e.SessionId, e.Type });
            entity.HasIndex(e => e.Path);
            entity.Property(e => e.Timestamp).IsRequired();
            entity.Property(e => e.Type).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Op).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Path).HasMaxLength(1000);
            entity.Property(e => e.Endpoints).HasMaxLength(500);
            entity.Property(e => e.Source).HasMaxLength(50);

            entity.HasOne(e => e.Session)
                .WithMany(s => s.EventRecords)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // StatsSample
        modelBuilder.Entity<StatsSample>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.SessionId, e.Timestamp });
            entity.HasIndex(e => new { e.SessionId, e.Pid, e.Timestamp });
            entity.Property(e => e.Timestamp).IsRequired();

            entity.HasOne(e => e.Session)
                .WithMany(s => s.StatsSamples)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
