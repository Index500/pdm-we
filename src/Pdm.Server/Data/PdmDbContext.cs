using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Pdm.Server.Data;

public sealed class PdmDbContext(DbContextOptions<PdmDbContext> options) : DbContext(options)
{
    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();

    public DbSet<VersionReference> VersionReferences => Set<VersionReference>();

    public DbSet<FileBlob> FileBlobs => Set<FileBlob>();

    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var props = new ValueConverter<Dictionary<string, string>, string>(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());
        var propsComparer = new ValueComparer<Dictionary<string, string>>(
            (a, c) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(c, (JsonSerializerOptions?)null),
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null).GetHashCode(),
            v => new Dictionary<string, string>(v));

        b.Entity<Document>(e =>
        {
            e.ToTable("documents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.FolderPath).HasMaxLength(512).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.PathKey).HasMaxLength(800).IsRequired();
            e.HasIndex(x => x.PathKey).IsUnique();
            e.Property(x => x.CadSystem).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Revision).HasMaxLength(8);
            e.Property(x => x.LockedBy).HasMaxLength(128);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.ReleasedBy).HasMaxLength(128);
            e.HasIndex(x => x.State);
            e.HasMany(x => x.Versions).WithOne(v => v.Document!).HasForeignKey(v => v.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_versions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DocumentId, x.VersionNumber }).IsUnique();
            e.HasIndex(x => x.BlobHash);
            e.HasIndex(x => x.CheckInId);
            e.Property(x => x.BlobHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.Comment).HasMaxLength(2000);
            e.Property(x => x.ReleasedRevision).HasMaxLength(8);
            e.Property(x => x.Properties).HasConversion(props, propsComparer);
            e.HasMany(x => x.References).WithOne(r => r.ParentVersion!).HasForeignKey(r => r.ParentVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<VersionReference>(e =>
        {
            e.ToTable("version_references");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ChildVersionId);
            e.HasIndex(x => new { x.ParentVersionId, x.ChildVersionId }).IsUnique();
            e.HasOne(x => x.ChildVersion).WithMany().HasForeignKey(x => x.ChildVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<FileBlob>(e =>
        {
            e.ToTable("file_blobs");
            e.HasKey(x => x.Hash);
            e.Property(x => x.Hash).HasMaxLength(64);
        });

        b.Entity<NumberSequence>(e =>
        {
            e.ToTable("number_sequences");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Revision).IsConcurrencyToken();
        });

        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => x.Id);
            e.Property(x => x.User).HasMaxLength(128);
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.Details).HasMaxLength(4000);
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => x.TimestampUtc);
        });
    }
}
