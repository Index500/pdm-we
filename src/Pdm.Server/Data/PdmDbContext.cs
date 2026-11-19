using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pdm.Contracts;

namespace Pdm.Server.Data;

public sealed class PdmDbContext(DbContextOptions<PdmDbContext> options) : DbContext(options)
{
    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();

    public DbSet<VersionReference> VersionReferences => Set<VersionReference>();

    public DbSet<DocumentSheet> DocumentSheets => Set<DocumentSheet>();

    public DbSet<Article> Articles => Set<Article>();
    public DbSet<StructureItem> StructureItems => Set<StructureItem>();
    public DbSet<Relation> Relations => Set<Relation>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<PdmUser> Users => Set<PdmUser>();
    public DbSet<ItemClass> Classes => Set<ItemClass>();
    public DbSet<SavedView> Views => Set<SavedView>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<CollectionItem> CollectionItems => Set<CollectionItem>();
    public DbSet<WorkTask> Tasks => Set<WorkTask>();

    public DbSet<ReleasePackage> Packages => Set<ReleasePackage>();

    public DbSet<ReleasePackageItem> PackageItems => Set<ReleasePackageItem>();
    public DbSet<WorkTaskDocument> TaskDocuments => Set<WorkTaskDocument>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<ErpOutboxEntry> ErpOutbox => Set<ErpOutboxEntry>();

    public DbSet<Derivative> Derivatives => Set<Derivative>();

    public DbSet<FileBlob> FileBlobs => Set<FileBlob>();

    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<FieldDefinition> FieldDefinitions => Set<FieldDefinition>();

    /// <summary>
    /// Standard-Felder ("fest definierte Spalten") nach Erweiterungsplan §3.5. Inventor-Namen aus den
    /// vorhandenen Vorlagen; HiCAD-Ziele aus Spike S1 (aktueller Plankopf, Standard-Map SchrFe_ausAttr.dat):
    /// _SZNATTRS05 Projektnr, _SZNATTRS29 Auftraggeber (Kunde), _SZNATTRS35 Index, _SZNATTRS04 Planinhalt (je Blatt).
    /// </summary>
    public static readonly FieldDefinition[] DefaultFields =
    [
        // 0.65.0 (Entscheidung 19): Die Projektnummer ordnet im PDM, steht aber nicht mehr im Schriftkopf - dort steht die
        // Auftragsnummer. Sie hat deshalb kein Ziel mehr im CAD.
        new() { Key = "projektnummer", Label = "Projektnummer", Level = FieldLevel.Project, Source = FieldSource.Project, SourceField = "Number", SortOrder = 10 },
        // Auftragsnummer (Entscheidung 19): von Hand je Dokument, vorbelegt aus dem Projekt - erst dessen Attribut
        // "PDM:auftragsnummer", sonst seine Nummer (so steht in Altprojekten wie 25033 weiter dieselbe Nummer im Plankopf).
        new() { Key = "auftragsnummer", Label = "Auftragsnummer", Level = FieldLevel.Document, Source = FieldSource.Manual, SourceField = "Number", InventorTarget = "Design Tracking Properties|Project", HiCadTarget = "Szene:_SZNATTRS05", SortOrder = 11 },
        new() { Key = "kunde", Label = "Kunde", Level = FieldLevel.Project, Source = FieldSource.Project, SourceField = "Customer", InventorTarget = "Inventor User Defined Properties|BENENNUNG1", HiCadTarget = "Szene:_SZNATTRS29", SortOrder = 20 },
        new() { Key = "projektbezeichnung", Label = "Projektbezeichnung", Level = FieldLevel.Project, Source = FieldSource.Project, SourceField = "Name", InventorTarget = "Inventor User Defined Properties|BENENNUNG2", SortOrder = 30 },
        new() { Key = "benennung", Label = "Inhalt / Benennung", Level = FieldLevel.Document, Source = FieldSource.Manual, InventorTarget = "Inventor User Defined Properties|BENENNUNG3", HiCadTarget = "Teil:$BB", SortOrder = 40 },
        new() { Key = "sachnummer", Label = "Sachnummer", Level = FieldLevel.Document, Source = FieldSource.Manual, InventorTarget = "Design Tracking Properties|Part Number", HiCadTarget = "Teil:$PDM_SACHNR", SortOrder = 50 },
        // 0.57.0: Zeichnungsnummer aus dem Dateinamen (ZNG-10001); Inventor-Zeichnungen tragen sie in der Part Number. Der HiCAD-Plankopf hat dafuer kein Feld.
        new() { Key = "zeichnungsnummer", Label = "Zeichnungsnummer", Level = FieldLevel.Document, Source = FieldSource.Pdm, SourceField = "DrawingNumber", InventorTarget = "Design Tracking Properties|Part Number", SortOrder = 55 },
        // E7: Planinhalt je Zeichnungsblatt im HiCAD-Plankopf (SchrFe_ausAttr.dat: _SZNATTRS04 -> Planinhalt)
        new() { Key = "planinhalt", Label = "Planinhalt", Level = FieldLevel.Sheet, Source = FieldSource.Manual, HiCadTarget = "Blatt:_SZNATTRS04", SortOrder = 45 },
        new() { Key = "index", Label = "Index", Level = FieldLevel.Document, Source = FieldSource.Pdm, SourceField = "Revision", InventorTarget = "Inventor User Defined Properties|CAK_INDEX", HiCadTarget = "Szene:_SZNATTRS35", SortOrder = 60 },
        new() { Key = "freigabedatum", Label = "Freigabedatum", Level = FieldLevel.Document, Source = FieldSource.Pdm, SourceField = "ReleasedAt", InventorTarget = "Design Tracking Properties|Engr Date Approved", SortOrder = 70 },
        new() { Key = "freigegebenvon", Label = "Freigegeben von", Level = FieldLevel.Document, Source = FieldSource.Pdm, SourceField = "ReleasedBy", InventorTarget = "Design Tracking Properties|Engr Approved By", SortOrder = 80 },
        new() { Key = "konstrukteur", Label = "Konstrukteur", Level = FieldLevel.Document, Source = FieldSource.Pdm, SourceField = "CreatedBy", InventorTarget = "Design Tracking Properties|Designer", SortOrder = 90 },
    ];

    protected override void OnModelCreating(ModelBuilder b)
    {
        var props = new ValueConverter<Dictionary<string, string>, string>(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => string.IsNullOrWhiteSpace(v)
                ? new Dictionary<string, string>()
                : JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());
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
            e.Property(x => x.DeletedBy).HasMaxLength(128);
            e.HasQueryFilter(x => x.DeletedAtUtc == null);
            e.Property(x => x.CadSystem).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Revision).HasMaxLength(8);
            e.Property(x => x.LockedBy).HasMaxLength(128);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.ReleasedBy).HasMaxLength(128);
            e.HasIndex(x => x.State);
            e.Property(x => x.LatestPreviewHash).HasMaxLength(64);
            e.Property(x => x.Fields).HasConversion(props, propsComparer);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.ProjectId);
            e.HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Class).WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.ClassId);
            e.HasIndex(x => x.ArticleId);
            e.HasMany(x => x.Versions).WithOne(v => v.Document!).HasForeignKey(v => v.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_versions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DocumentId, x.VersionNumber }).IsUnique();
            e.HasIndex(x => x.BlobHash);
            e.HasIndex(x => x.CheckInId);
            e.Property(x => x.FolderPath).HasMaxLength(512);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.BlobHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.Comment).HasMaxLength(2000);
            e.Property(x => x.ReleasedRevision).HasMaxLength(8);
            e.Property(x => x.PreviewHash).HasMaxLength(64);
            e.Property(x => x.Properties).HasConversion(props, propsComparer);
            e.HasMany(x => x.References).WithOne(r => r.ParentVersion!).HasForeignKey(r => r.ParentVersionId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Sheets).WithOne().HasForeignKey(s => s.DocumentVersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Structure).WithOne().HasForeignKey(s => s.ParentVersionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DocumentSheet>(e =>
        {
            e.ToTable("document_sheets");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DocumentVersionId, x.SheetIndex }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(256).IsRequired();
            e.Property(x => x.Attributes).HasConversion(props, propsComparer);
            e.Property(x => x.PreviewHash).HasMaxLength(64);
        });

        b.Entity<VersionReference>(e =>
        {
            e.ToTable("version_references");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ChildVersionId);
            e.HasIndex(x => new { x.ParentVersionId, x.ChildVersionId }).IsUnique();
            e.HasOne(x => x.ChildVersion).WithMany().HasForeignKey(x => x.ChildVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Article>(e =>
        {
            e.ToTable("articles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Name).HasMaxLength(256).IsRequired();
            e.Property(x => x.PartNumber).HasMaxLength(128);
            e.HasIndex(x => x.PartNumber);
            e.Property(x => x.StandardDesignation).HasMaxLength(256);
            e.Property(x => x.Revision).HasMaxLength(8);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.ReleasedBy).HasMaxLength(128);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
            // ein Artikel je Hauptdokument - ausser HiCAD-Szenenteilen (Entscheidung 15): dort einer je Szene und Position
            e.HasIndex(x => x.MainDocumentId).IsUnique().HasFilter("\"ScenePosition\" IS NULL");
            e.HasIndex(x => new { x.MainDocumentId, x.ScenePosition }).IsUnique().HasFilter("\"ScenePosition\" IS NOT NULL");
            e.Property(x => x.LibraryKey).HasMaxLength(256);
            e.Property(x => x.ScenePosition).HasMaxLength(32);
            e.Property(x => x.Material).HasMaxLength(128);
            e.HasIndex(x => x.LibraryKey).IsUnique();
            e.HasQueryFilter(x => x.DeletedAtUtc == null);
        });

        b.Entity<ItemClass>(e =>
        {
            e.ToTable("classes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Target).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Description).HasMaxLength(512);
            e.Property(x => x.AutoRule).HasMaxLength(128);
        });

        b.Entity<SavedView>(e =>
        {
            e.ToTable("views");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Owner).HasMaxLength(128);
            e.Property(x => x.Query).HasMaxLength(256);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.HiddenColumns).HasMaxLength(512);
            e.Property(x => x.Advanced).HasMaxLength(4000);
        });

        b.Entity<Collection>(e =>
        {
            e.ToTable("collections");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Description).HasMaxLength(512);
            e.Property(x => x.Owner).HasMaxLength(128);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.CollectionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CollectionItem>(e =>
        {
            e.ToTable("collection_items");
            e.HasKey(x => new { x.CollectionId, x.DocumentId });
            e.HasIndex(x => x.DocumentId);
            e.Property(x => x.AddedBy).HasMaxLength(128);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PdmUser>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Login).HasMaxLength(128).IsRequired();
            e.Property(x => x.LoginKey).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.LoginKey).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(128);
        });

        b.Entity<WorkTask>(e =>
        {
            e.ToTable("tasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Title).HasMaxLength(256).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1024);
            e.Property(x => x.AssignedTo).HasMaxLength(128);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.DoneBy).HasMaxLength(128);
            e.Property(x => x.Result).HasMaxLength(256);
            e.HasIndex(x => x.Status);
            e.HasMany(x => x.Documents).WithOne().HasForeignKey(d => d.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<WorkTaskDocument>(e =>
        {
            e.ToTable("task_documents");
            e.HasKey(x => new { x.TaskId, x.DocumentId });
            e.HasIndex(x => x.DocumentId);
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ReleasePackage>(e =>
        {
            e.ToTable("release_packages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.ChangeNote).HasMaxLength(2000);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Status);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.AssignedTo).HasMaxLength(128);
            e.Property(x => x.ClosedBy).HasMaxLength(128);
            e.Property(x => x.Comment).HasMaxLength(2000);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.PackageId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ReleasePackageItem>(e =>
        {
            e.ToTable("release_package_items");
            e.HasKey(x => new { x.PackageId, x.DocumentId });
            e.HasIndex(x => x.DocumentId);
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Issue>(e =>
        {
            e.ToTable("issues");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DocumentId, x.Recipient });
            e.HasIndex(x => x.IssuedAtUtc);
            e.Property(x => x.Revision).HasMaxLength(8);
            e.Property(x => x.Format).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.IssuedFile).HasMaxLength(260);
            e.Property(x => x.Recipient).HasMaxLength(128).IsRequired();
            e.Property(x => x.Note).HasMaxLength(512);
            e.Property(x => x.IssuedBy).HasMaxLength(128);
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Relation>(e =>
        {
            e.ToTable("relations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Note).HasMaxLength(512);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.HasIndex(x => x.SourceDocumentId);
            e.HasIndex(x => x.SourceArticleId);
            e.HasIndex(x => x.TargetDocumentId);
            e.HasOne(x => x.TargetDocument).WithMany().HasForeignKey(x => x.TargetDocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.SourceDocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.SourceArticleId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StructureItem>(e =>
        {
            e.ToTable("structure_items");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ParentVersionId);
            e.HasIndex(x => x.ChildDocumentId);
            e.HasIndex(x => x.ChildArticleId);
            e.Property(x => x.BomStructure).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ItemNumber).HasMaxLength(32);
            e.Property(x => x.Quantity).HasPrecision(18, 4);
            e.Property(x => x.TotalQuantity).HasMaxLength(64);
            e.Property(x => x.Within).HasMaxLength(32);
            e.HasOne(x => x.ChildDocument).WithMany().HasForeignKey(x => x.ChildDocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ChildArticle).WithMany().HasForeignKey(x => x.ChildArticleId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ErpOutboxEntry>(e =>
        {
            e.ToTable("erp_outbox");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Trigger).HasMaxLength(16);
            e.Property(x => x.ArticleNumber).HasMaxLength(64);
            e.Property(x => x.LastError).HasMaxLength(4000);
            // Der Hintergrundsender fragt genau danach: offen und faellig.
            e.HasIndex(x => new { x.Status, x.NextAttemptUtc });
            e.HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Job>(e =>
        {
            e.ToTable("jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Format).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.Worker).HasMaxLength(128);
            e.Property(x => x.Message).HasMaxLength(4000);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            e.HasIndex(x => x.DocumentId);
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Derivative>(e =>
        {
            e.ToTable("derivatives");
            e.HasKey(x => x.Id);
            e.Property(x => x.Format).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Revision).HasMaxLength(8);
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.BlobHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.Generator).HasMaxLength(128);
            e.HasIndex(x => new { x.DocumentId, x.VersionNumber, x.Format });
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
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

        b.Entity<Project>(e =>
        {
            e.ToTable("projects");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.Name).HasMaxLength(256).IsRequired();
            e.Property(x => x.Customer).HasMaxLength(256);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(128);
            e.Property(x => x.Attributes).HasConversion(props, propsComparer);
            e.Property(x => x.Team).HasMaxLength(2000);
            e.Ignore(x => x.TeamList);
        });

        b.Entity<FieldDefinition>(e =>
        {
            e.ToTable("field_definitions");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Label).HasMaxLength(128).IsRequired();
            e.Property(x => x.Level).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.SourceField).HasMaxLength(64);
            e.Property(x => x.InventorTarget).HasMaxLength(256);
            e.Property(x => x.HiCadTarget).HasMaxLength(256);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Options).HasMaxLength(1024);
            e.HasIndex(x => x.ClassId);
            e.HasOne<ItemClass>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Cascade);
            e.HasData(DefaultFields);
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
