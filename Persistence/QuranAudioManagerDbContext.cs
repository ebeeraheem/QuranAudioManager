using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;

namespace QuranAudioManager.Persistence;

public sealed class QuranAudioManagerDbContext(DbContextOptions<QuranAudioManagerDbContext> options) : DbContext(options)
{
    public DbSet<Reciter> Reciters => Set<Reciter>();

    public DbSet<RecitationFile> RecitationFiles => Set<RecitationFile>();

    public DbSet<RemoteObject> RemoteObjects => Set<RemoteObject>();

    public DbSet<AppJob> Jobs => Set<AppJob>();

    public DbSet<JobEvent> JobEvents => Set<JobEvent>();

    public DbSet<R2StructureScan> R2StructureScans => Set<R2StructureScan>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Reciter>(entity =>
        {
            entity.HasIndex(reciter => reciter.SourceSiteId)
                .IsUnique();
            entity.HasIndex(reciter => reciter.NormalizedName);

            entity.Property(reciter => reciter.SourceSiteId).HasMaxLength(64);
            entity.Property(reciter => reciter.DisplayName).HasMaxLength(256);
            entity.Property(reciter => reciter.NormalizedName).HasMaxLength(256);
            entity.Property(reciter => reciter.SourcePageUrl).HasMaxLength(1024);
            entity.Property(reciter => reciter.CollectionKind).HasConversion<string>().HasMaxLength(64);
        });

        modelBuilder.Entity<RecitationFile>(entity =>
        {
            entity.HasIndex(file => new { file.ReciterId, file.SurahNumber, file.SourceDownloadUrl })
                .IsUnique();

            entity.Property(file => file.SurahName).HasMaxLength(128);
            entity.Property(file => file.DurationText).HasMaxLength(64);
            entity.Property(file => file.SourceDownloadUrl).HasMaxLength(2048);
            entity.Property(file => file.SourceExtension).HasMaxLength(16);
            entity.Property(file => file.LocalPath).HasMaxLength(1024);
            entity.Property(file => file.LocalStatus).HasConversion<string>().HasMaxLength(64);
            entity.Property(file => file.ValidationStatus).HasConversion<string>().HasMaxLength(64);
            entity.Property(file => file.RemoteStatus).HasConversion<string>().HasMaxLength(64);
            entity.Property(file => file.ErrorMessage).HasMaxLength(2048);

            entity.HasOne(file => file.Reciter)
                .WithMany(reciter => reciter.Files)
                .HasForeignKey(file => file.ReciterId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RemoteObject>(entity =>
        {
            entity.HasIndex(remoteObject => new { remoteObject.BucketName, remoteObject.Key })
                .IsUnique();

            entity.Property(remoteObject => remoteObject.BucketName).HasMaxLength(256);
            entity.Property(remoteObject => remoteObject.Key).HasMaxLength(1024);
            entity.Property(remoteObject => remoteObject.KeyPrefix).HasMaxLength(128);
            entity.Property(remoteObject => remoteObject.ParsedReciterName).HasMaxLength(256);
            entity.Property(remoteObject => remoteObject.ETag).HasMaxLength(256);
            entity.Property(remoteObject => remoteObject.ParseStatus).HasConversion<string>().HasMaxLength(64);
        });

        modelBuilder.Entity<AppJob>(entity =>
        {
            entity.HasIndex(job => job.HangfireJobId);

            entity.Property(job => job.HangfireJobId).HasMaxLength(128);
            entity.Property(job => job.Type).HasConversion<string>().HasMaxLength(64);
            entity.Property(job => job.Status).HasConversion<string>().HasMaxLength(64);
            entity.Property(job => job.RequestedReciterName).HasMaxLength(256);
            entity.Property(job => job.ErrorMessage).HasMaxLength(2048);
        });

        modelBuilder.Entity<JobEvent>(entity =>
        {
            entity.HasIndex(jobEvent => new { jobEvent.JobId, jobEvent.CreatedAtUtc });

            entity.Property(jobEvent => jobEvent.Severity).HasConversion<string>().HasMaxLength(32);
            entity.Property(jobEvent => jobEvent.Message).HasMaxLength(2048);
            entity.Property(jobEvent => jobEvent.RelatedReciterName).HasMaxLength(256);

            entity.HasOne(jobEvent => jobEvent.Job)
                .WithMany(job => job.Events)
                .HasForeignKey(jobEvent => jobEvent.JobId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<R2StructureScan>(entity =>
        {
            entity.HasIndex(scan => scan.ScannedAtUtc);
            entity.HasIndex(scan => scan.JobId);

            entity.Property(scan => scan.BucketName).HasMaxLength(256);
            entity.Property(scan => scan.ResultJson).HasColumnType("nvarchar(max)");

            entity.HasOne(scan => scan.Job)
                .WithMany()
                .HasForeignKey(scan => scan.JobId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
