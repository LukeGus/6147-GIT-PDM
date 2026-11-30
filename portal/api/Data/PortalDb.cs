using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Pdm.Portal.Data;

public sealed class PortalDb(DbContextOptions<PortalDb> options) : DbContext(options)
{
    public DbSet<IndexedCommit> Commits => Set<IndexedCommit>();
    public DbSet<PdmFile> Files => Set<PdmFile>();
    public DbSet<FileVersion> Versions => Set<FileVersion>();
    public DbSet<FileReference> References => Set<FileReference>();
    public DbSet<RepoSettings> Settings => Set<RepoSettings>();
    public DbSet<NumberCounter> NumberCounters => Set<NumberCounter>();
    public DbSet<NumberReservation> Reservations => Set<NumberReservation>();
    public DbSet<LockMirror> Locks => Set<LockMirror>();
    public DbSet<Release> Releases => Set<Release>();
    public DbSet<ShopFile> ShopFiles => Set<ShopFile>();
    public DbSet<StoredBlob> Blobs => Set<StoredBlob>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<IndexState> IndexStates => Set<IndexState>();
    public DbSet<ShopMark> ShopMarks => Set<ShopMark>();
    public DbSet<ClientSeen> Clients => Set<ClientSeen>();
    public DbSet<PurgedDeletion> PurgedDeletions => Set<PurgedDeletion>();
    public DbSet<UserToken> UserTokens => Set<UserToken>();
    public DbSet<CheckoutNote> CheckoutNotes => Set<CheckoutNote>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<LibraryRequest> LibraryRequests => Set<LibraryRequest>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<IndexedCommit>(e =>
        {
            e.ToTable("commits");
            e.HasIndex(x => new { x.Repo, x.Sha }).IsUnique();
            e.HasIndex(x => new { x.Repo, x.Seq }).IsUnique();
        });

        b.Entity<PdmFile>(e =>
        {
            e.ToTable("files");
            e.Property(x => x.Properties).HasColumnType("jsonb");
            e.HasGeneratedTsVectorColumn(x => x.SearchVector, "simple", x => new { x.SearchText })
                .HasIndex(x => x.SearchVector).HasMethod("GIN");
            e.HasIndex(x => new { x.Repo, x.Path });
            e.HasIndex(x => x.Number);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.HasMany(x => x.Versions).WithOne(x => x.File).HasForeignKey(x => x.FileId);
            e.HasOne(x => x.DeletedCommit).WithMany().HasForeignKey(x => x.DeletedCommitId);
        });

        b.Entity<FileVersion>(e =>
        {
            e.ToTable("file_versions");
            e.Property(x => x.Meta).HasColumnType("jsonb");
            e.HasIndex(x => new { x.Repo, x.Seq });
            e.HasIndex(x => new { x.FileId, x.Seq });
            e.HasIndex(x => x.LfsOid);
            e.HasOne(x => x.Commit).WithMany().HasForeignKey(x => x.CommitId);
            e.HasMany(x => x.References).WithOne(x => x.Version).HasForeignKey(x => x.VersionId);
        });

        b.Entity<FileReference>(e =>
        {
            e.ToTable("file_references");
            e.HasIndex(x => x.ChildPath);
        });

        b.Entity<RepoSettings>(e =>
        {
            e.ToTable("repo_settings");
            e.Property(x => x.Json).HasColumnType("jsonb");
            e.HasIndex(x => new { x.Repo, x.Seq });
        });

        b.Entity<NumberCounter>(e => e.ToTable("number_counters").HasKey(x => new { x.Season, x.Subsystem }));

        b.Entity<NumberReservation>(e =>
        {
            e.ToTable("number_reservations");
            // A number is taken once while its reservation is active.
            e.HasIndex(x => x.Number).IsUnique().HasFilter("released_at IS NULL");
            e.HasIndex(x => new { x.Season, x.Subsystem });
            e.HasIndex(x => x.ReservedBy);
        });

        b.Entity<LockMirror>(e =>
        {
            e.ToTable("locks");
            e.HasKey(x => new { x.Repo, x.LockId });
            e.HasIndex(x => new { x.Repo, x.Path });
        });

        b.Entity<Release>(e =>
        {
            e.ToTable("releases");
            e.HasIndex(x => new { x.Repo, x.Number, x.Revision }).IsUnique();
            e.HasIndex(x => x.FileId);
            e.HasOne(x => x.File).WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.ShopFiles).WithOne(x => x.Release).HasForeignKey(x => x.ReleaseId);
        });

        b.Entity<ShopFile>(e => e.ToTable("shop_files").HasIndex(x => new { x.ReleaseId, x.Name }).IsUnique());
        b.Entity<StoredBlob>(e => e.ToTable("blobs").HasKey(x => new { x.Oid, x.Name }));
        b.Entity<Activity>(e => e.ToTable("activity").HasIndex(x => x.Time));
        b.Entity<IndexState>(e => e.ToTable("index_state").HasKey(x => x.Repo));
        b.Entity<ShopMark>(e =>
        {
            e.ToTable("shop_marks").HasKey(x => x.ReleaseId);
            e.HasOne<Release>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ClientSeen>(e => e.ToTable("clients_seen").HasKey(x => new { x.User, x.Client }));
        b.Entity<PurgedDeletion>(e => e.ToTable("purged_deletions").HasKey(x => new { x.Repo, x.Path, x.CommitSha }));
        b.Entity<UserToken>(e => e.ToTable("user_tokens").HasKey(x => x.Login));
        b.Entity<CheckoutNote>(e => e.ToTable("checkout_notes").HasKey(x => new { x.Repo, x.LockId }));
        b.Entity<Notification>(e =>
        {
            e.ToTable("notifications");
            e.HasIndex(x => new { x.User, x.Id });
        });
        b.Entity<LibraryRequest>(e =>
        {
            e.ToTable("library_requests");
            e.HasIndex(x => new { x.Repo, x.Status });
        });
    }
}

// Used by "dotnet ef migrations add". The connection string is not used to make migrations.
public sealed class PortalDbFactory : IDesignTimeDbContextFactory<PortalDb>
{
    public PortalDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PortalDb>()
            .UseNpgsql("Host=localhost;Database=design").UseSnakeCaseNamingConvention().Options);
}
