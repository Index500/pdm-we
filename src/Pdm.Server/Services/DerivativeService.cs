using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>Automatik bei Freigabe (Entscheidung 4 vom 10.11.2026), einstellbar unter Pdm:Derivatives.</summary>
public sealed class DerivativeOptions
{
    public bool OnRelease { get; set; } = true;

    /// <summary>Wie lange ein Worker einen Auftrag behalten darf, bevor er erneut vergeben wird.</summary>
    public int LeaseMinutes { get; set; } = 30;

    public int MaxAttempts { get; set; } = 3;
}

/// <summary>
/// Ableitungen und Auftraege an den Worker (Erweiterung E4, Erweiterungsplan §3.4 und §4.3).
/// Der Server erzeugt keine Dateien selbst: Er verteilt Auftraege, der Worker auf einem Rechner mit Inventor holt sie ab,
/// erzeugt die Datei, laedt sie in den Tresor und meldet das Ergebnis.
/// </summary>
public sealed class DerivativeService(PdmDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<DerivativeOptions> options,
    ILogger<DerivativeService> log, WorkerRegistry workers)
{
    /// <summary>Kennung in den Eigenschaften einer Version fuer Blechteile (vom Client beim Check-in gesetzt).</summary>
    public const string SubTypeProperty = PdmPropertyNames.SubType;

    // ------------------------------------------------------------------ Welche Formate passen?

    public static IReadOnlyList<DerivativeFormat> DefaultFormats(Document doc, DocumentVersion version) => doc.Kind switch
    {
        // HiCAD-Szene (E7): Zeichnungsblaetter als PDF und DWG, das 3D-Modell als STEP, mit Blechteilen die DXF-Abwicklungen (E7f)
        DocumentKind.Scene when doc.CadSystem == CadSystem.HiCad && HasSheetMetal(version) =>
            [DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step, DerivativeFormat.Dxf],
        DocumentKind.Scene when doc.CadSystem == CadSystem.HiCad => [DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step],
        DocumentKind.Drawing => [DerivativeFormat.Pdf, DerivativeFormat.Dwg],
        DocumentKind.Assembly => [DerivativeFormat.Step],
        DocumentKind.Part when IsSheetMetal(version) => [DerivativeFormat.Step, DerivativeFormat.Dxf],
        DocumentKind.Part => [DerivativeFormat.Step],
        _ => [],
    };

    /// <summary>HiCAD-Szene mit Blechteilen (Zaehler vom Plugin beim Einchecken, E7f).</summary>
    public static bool HasSheetMetal(DocumentVersion v) =>
        v.Properties.TryGetValue(PdmPropertyNames.SheetMetalCount, out var s) && int.TryParse(s, out var n) && n > 0;

    public static bool IsSheetMetal(DocumentVersion v) =>
        v.Properties.TryGetValue(SubTypeProperty, out var s) && s.Equals("SheetMetal", StringComparison.OrdinalIgnoreCase);

    /// <summary>Grund, warum ein Format fuer dieses Dokument nicht geht (null = geht).</summary>
    public static string? NotApplicable(Document doc, DocumentVersion v, DerivativeFormat format)
    {
        if (format == DerivativeFormat.PdfSheets) return $"{doc.FileName}: „PDF je Blatt“ entsteht zusammen mit der PDF (bei mehreren Blättern).";
        if (format == DerivativeFormat.Mesh) return $"{doc.FileName}: die „3D-Ansicht“ entsteht zusammen mit dem STEP.";
        if (format == DerivativeFormat.Preview)
        {
            // Inventor-Dateien tragen ihr Vorschaubild selbst (Windows-Vorschau beim Einchecken)
            return doc.CadSystem == CadSystem.HiCad && doc.Kind == DocumentKind.Scene
                ? null
                : $"{doc.FileName}: Vorschau als Auftrag nur für HiCAD-Szenen.";
        }
        if (doc.CadSystem == CadSystem.HiCad)
        {
            if (doc.Kind != DocumentKind.Scene) return $"{doc.FileName}: aus HiCAD gibt es Ableitungen nur für Szenen (SZA).";
            return format == DerivativeFormat.Dxf && !HasSheetMetal(v)
                ? $"{doc.FileName}: DXF-Abwicklung nur für Szenen mit Blechteilen (beim letzten Einchecken keine gefunden)."
                : null;
        }
        if (doc.CadSystem != CadSystem.Inventor) return $"{doc.FileName}: Ableitungen gibt es nur für Inventor und HiCAD.";
        return (format, doc.Kind) switch
        {
            (DerivativeFormat.Pdf or DerivativeFormat.Dwg, DocumentKind.Drawing) => null,
            (DerivativeFormat.Step, DocumentKind.Part or DocumentKind.Assembly) => null,
            (DerivativeFormat.Dxf, DocumentKind.Part) when IsSheetMetal(v) => null,
            (DerivativeFormat.Dxf, _) => $"{doc.FileName}: DXF-Abwicklung nur für Blechteile.",
            _ => $"{doc.FileName}: {format} passt nicht zu {Texts.Kind(doc.Kind)}.",
        };
    }

    /// <summary>Dateiname wie heute im Auftragsordner: 25031_rev.001.pdf; Entwurf: 25031_v3_ENTWURF.pdf.</summary>
    public static string TargetFileName(string sourceFileName, DerivativeFormat format, bool released, string revision, int version)
    {
        var name = Path.GetFileNameWithoutExtension(sourceFileName);
        if (format == DerivativeFormat.Preview) return $"{name}_v{version}_Vorschau.png";
        var ext = format switch { DerivativeFormat.Pdf => "pdf", DerivativeFormat.Dwg => "dwg", DerivativeFormat.Step => "stp", _ => "dxf" };
        return released ? $"{name}_rev.{revision}.{ext}" : $"{name}_v{version}_ENTWURF.{ext}";
    }

    // ------------------------------------------------------------------ Auftraege anlegen

    /// <summary>Ableitungen anfordern (Explorer). Laufende gleiche Auftraege werden nicht doppelt angelegt.</summary>
    public async Task<IReadOnlyList<Job>> RequestAsync(DeriveRequest request, string user, CancellationToken ct)
    {
        var ids = request.DocumentIds?.Distinct().ToList() ?? [];
        if (ids.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        var docs = await db.Documents.Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        if (docs.Count != ids.Count) throw PdmException.NotFound("Dokument nicht gefunden.");
        var latest = await LatestVersionsAsync(docs, ct);
        var settings = await ProjectAttributesAsync(docs, ct);

        var problems = new List<string>();
        var wanted = new List<(Document Doc, DocumentVersion Version, DerivativeFormat Format)>();
        foreach (var doc in docs)
        {
            if (!latest.TryGetValue(doc.Id, out var v)) { problems.Add($"{doc.FileName}: keine Version eingecheckt."); continue; }
            // ausdrueckliche Formate gelten immer; "Standard" richtet sich nach den Einstellungen des Projekts
            var formats = request.Formats is { Count: > 0 } f ? f.Distinct().ToList() : ProjectFormats(doc, v, settings).ToList();
            if (formats.Count == 0)
            {
                problems.Add(DefaultFormats(doc, v).Count == 0
                    ? $"{doc.FileName}: keine Ableitung für {Texts.Kind(doc.Kind)} vorgesehen."
                    : $"{doc.FileName}: im Projekt sind keine Standard-Ableitungen für {Texts.Kind(doc.Kind)} eingeschaltet. Ein Format gezielt wählen geht trotzdem.");
            }
            foreach (var format in formats)
            {
                if (NotApplicable(doc, v, format) is { } why) problems.Add(why);
                else wanted.Add((doc, v, format));
            }
        }
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status400BadRequest, PdmProblemCodes.NotSupported, "Nicht alle Ableitungen sind möglich.", problems);
        }

        var jobs = await AddJobsAsync(wanted, JobTrigger.Manual, user, ct);
        await db.SaveChangesAsync(ct);
        return jobs;
    }

    /// <summary>Bei Freigabe: Standardformate fuer alle freigegebenen Inventor-Dokumente und HiCAD-Szenen (in der Transaktion der Freigabe, ohne Speichern).</summary>
    public async Task EnqueueForReleaseAsync(IEnumerable<Document> docs, IReadOnlyDictionary<Guid, DocumentVersion> versions, string user, CancellationToken ct)
    {
        if (!options.Value.OnRelease) return;
        var candidates = docs.Where(d => d.CadSystem is CadSystem.Inventor or CadSystem.HiCad && versions.ContainsKey(d.Id)).ToList();
        var settings = await ProjectAttributesAsync(candidates, ct);
        var wanted = candidates
            .SelectMany(d => ProjectFormats(d, versions[d.Id], settings).Select(f => (d, versions[d.Id], f)))
            .ToList();
        var jobs = await AddJobsAsync(wanted, JobTrigger.Release, user, ct);
        if (jobs.Count > 0) log.LogInformation("Freigabe: {Count} Ableitungsaufträge angelegt", jobs.Count);
    }

    /// <summary>
    /// Vorschau nachholen (Version 0.48.0): Auftraege fuer alle HiCAD-Szenen ohne Vorschaubild der neuesten Version,
    /// wahlweise nur in einem Projekt. Das HiCAD-Plugin erledigt sie wie Ableitungen (Szene im eigenen Slot laden, SnapShot).
    /// </summary>
    public async Task<IReadOnlyList<Job>> RequestMissingPreviewsAsync(Guid? projectId, string user, CancellationToken ct)
    {
        var query = db.Documents.Where(d => d.CadSystem == CadSystem.HiCad && d.Kind == DocumentKind.Scene && d.LatestVersion > 0);
        if (projectId is not null) query = query.Where(d => d.ProjectId == projectId);
        var docs = await query.ToListAsync(ct);
        if (docs.Count == 0) return [];
        var latest = await LatestVersionsAsync(docs, ct);
        // auch Szenen mit mehreren Blaettern, denen ein Blattbild fehlt (0.50.0)
        var versionIds = latest.Values.Select(v => v.Id).ToList();
        var sheetsWithoutImage = (await db.DocumentSheets.Where(s => versionIds.Contains(s.DocumentVersionId))
                .GroupBy(s => s.DocumentVersionId)
                .Select(g => new { g.Key, Count = g.Count(), Missing = g.Count(s => s.PreviewHash == null) })
                .ToListAsync(ct))
            .Where(x => x.Count > 1 && x.Missing > 0).Select(x => x.Key).ToHashSet();
        var wanted = docs.Where(d => latest.TryGetValue(d.Id, out var v) && (v.PreviewHash is null || sheetsWithoutImage.Contains(v.Id)))
            .Select(d => (d, latest[d.Id], DerivativeFormat.Preview)).ToList();
        var jobs = await AddJobsAsync(wanted, JobTrigger.Manual, user, ct);
        await db.SaveChangesAsync(ct);
        return jobs;
    }

    /// <summary>
    /// Beim Einchecken (0.50.0): neue Versionen von HiCAD-Szenen mit mehreren Blaettern bekommen einen Vorschau-Auftrag,
    /// damit das Plugin ein Bild je Blatt erzeugt (im eigenen Slot, die Szene des Anwenders bleibt unberuehrt).
    /// Ohne Speichern - Teil der Check-in-Transaktion.
    /// </summary>
    public async Task EnqueueSheetPreviewsAsync(IEnumerable<(Document Doc, DocumentVersion Version, int SheetCount)> checkedIn, string user, CancellationToken ct)
    {
        var wanted = checkedIn.Where(x => x.Doc.CadSystem == CadSystem.HiCad && x.Doc.Kind == DocumentKind.Scene && x.SheetCount > 1)
            .Select(x => (x.Doc, x.Version, DerivativeFormat.Preview)).ToList();
        if (wanted.Count > 0) await AddJobsAsync(wanted, JobTrigger.Manual, user, ct);
    }

    /// <summary>Projektattribute je Projekt-Id der Dokumente (fuer die Konvertierungsoptionen).</summary>
    private async Task<Dictionary<Guid, Dictionary<string, string>>> ProjectAttributesAsync(IEnumerable<Document> docs, CancellationToken ct)
    {
        var ids = docs.Where(d => d.ProjectId is not null).Select(d => d.ProjectId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Attributes, ct);
    }

    /// <summary>Standardformate des Dokuments, eingeschraenkt auf die im Projekt eingeschalteten.</summary>
    private static IEnumerable<DerivativeFormat> ProjectFormats(Document doc, DocumentVersion v, Dictionary<Guid, Dictionary<string, string>> settings)
    {
        var allowed = doc.ProjectId is { } p && settings.TryGetValue(p, out var a) ? ProjectSettings.ReleaseFormats(a) : null;
        return DefaultFormats(doc, v).Where(f => allowed is null || allowed.Contains(f));
    }

    private async Task<List<Job>> AddJobsAsync(List<(Document Doc, DocumentVersion Version, DerivativeFormat Format)> wanted, JobTrigger trigger, string user, CancellationToken ct)
    {
        var docIds = wanted.Select(w => w.Doc.Id).Distinct().ToList();
        var open = await db.Jobs.Where(j => docIds.Contains(j.DocumentId) && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running)).ToListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var result = new List<Job>();
        foreach (var (doc, version, format) in wanted)
        {
            var existing = open.FirstOrDefault(j => j.DocumentId == doc.Id && j.VersionNumber == version.VersionNumber && j.Format == format);
            if (existing is not null) { result.Add(existing); continue; }
            var job = new Job
            {
                Id = Guid.NewGuid(),
                DocumentId = doc.Id,
                VersionNumber = version.VersionNumber,
                Format = format,
                Trigger = trigger,
                CreatedBy = user,
                CreatedAtUtc = now,
            };
            db.Jobs.Add(job);
            open.Add(job);
            result.Add(job);
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user, Action = "DeriveRequested", DocumentId = doc.Id,
                Details = $"{doc.Number} {doc.FileName} Version {version.VersionNumber}: {format} ({(trigger == JobTrigger.Release ? "bei Freigabe" : "manuell")})",
            });
        }
        return result;
    }

    public async Task CancelAsync(Guid jobId, string user, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct) ?? throw PdmException.NotFound("Auftrag nicht gefunden.");
        if (job.Status != JobStatus.Queued)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition, "Nur wartende Aufträge können abgebrochen werden.");
        }
        job.Status = JobStatus.Canceled;
        job.FinishedAtUtc = time.GetUtcNow().UtcDateTime;
        job.Message = "Abgebrochen von " + user;
        job.Revision++;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Fehlgeschlagene oder abgebrochene Auftraege fuer dieselbe Version erneut einreihen, mit frischen Versuchen.
    /// Gibt es fuer Dokument, Version und Format schon einen offenen Auftrag, bleibt es bei dem.
    /// </summary>
    public async Task<List<Job>> RetryAsync(IReadOnlyList<Guid>? jobIds, string user, CancellationToken ct)
    {
        var ids = jobIds?.Distinct().ToList() ?? [];
        if (ids.Count == 0) throw PdmException.BadRequest("Keine Aufträge angegeben.");
        // ohne Filter, damit ein Auftrag zu einem Dokument im Papierkorb eine klare Meldung bekommt statt "nicht gefunden"
        var jobs = await db.Jobs.IgnoreQueryFilters().Include(j => j.Document).Where(j => ids.Contains(j.Id)).ToListAsync(ct);
        if (jobs.Count != ids.Count) throw PdmException.NotFound("Auftrag nicht gefunden.");

        var problems = new List<string>();
        foreach (var job in jobs)
        {
            var name = $"{job.Document!.FileName} ({job.Format})";
            if (job.Status is not (JobStatus.Failed or JobStatus.Canceled)) problems.Add($"{name}: nur fehlgeschlagene oder abgebrochene Aufträge können wiederholt werden.");
            else if (job.Document.DeletedAtUtc is not null) problems.Add($"{name}: das Dokument liegt im Papierkorb.");
        }
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition, "Nicht alle Aufträge können wiederholt werden.", problems);
        }

        var docIds = jobs.Select(j => j.DocumentId).Distinct().ToList();
        var open = await db.Jobs.Include(j => j.Document).Where(j => docIds.Contains(j.DocumentId) && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running)).ToListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var result = new List<Job>();
        foreach (var job in jobs)
        {
            var existing = open.FirstOrDefault(o => o.DocumentId == job.DocumentId && o.VersionNumber == job.VersionNumber && o.Format == job.Format);
            if (existing is not null) { result.Add(existing); continue; }
            job.Status = JobStatus.Queued;
            job.Attempts = 0;
            job.Worker = null;
            job.StartedAtUtc = null;
            job.FinishedAtUtc = null;
            job.LeaseUntilUtc = null;
            job.Message = null;
            job.Revision++;
            open.Add(job);
            result.Add(job);
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user, Action = "DeriveRetried", DocumentId = job.DocumentId,
                Details = $"{job.Document!.Number} {job.Document.FileName} Version {job.VersionNumber}: {job.Format} erneut eingereiht",
            });
        }
        await db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>Gemeldete Worker, jeweils mit dem Auftrag, an dem sie gerade arbeiten.</summary>
    public async Task<List<WorkerInfo>> WorkersAsync(CancellationToken ct)
    {
        var running = await db.Jobs.AsNoTracking().Include(j => j.Document)
            .Where(j => j.Status == JobStatus.Running && j.Worker != null).ToListAsync(ct);
        return workers.All().Select(w => w with
        {
            CurrentJob = running.Where(j => string.Equals(j.Worker, w.Name, StringComparison.OrdinalIgnoreCase))
                .Select(j => $"{j.Document?.FileName} ({j.Format})").FirstOrDefault(),
        }).ToList();
    }

    // ------------------------------------------------------------------ Worker

    /// <summary>
    /// Naechsten passenden Auftrag uebernehmen (oder null). Ein abgelaufener Auftrag eines verstummten Workers
    /// wird erneut vergeben, nach <see cref="DerivativeOptions.MaxAttempts"/> Versuchen als Fehler beendet.
    /// </summary>
    public async Task<JobWork?> ClaimAsync(ClaimRequest request, string user, CancellationToken ct)
    {
        var formats = request.Formats?.ToList() ?? [];
        // E7: HiCAD-Szenen erzeugt das HiCAD-Plugin, Inventor-Dateien der Worker (aeltere Worker fragen ohne Angabe)
        var cads = request.CadSystems is { Count: > 0 } c ? c.ToList() : [CadSystem.Inventor];
        var worker = string.IsNullOrWhiteSpace(request.Worker) ? user : request.Worker.Trim();
        workers.Seen(worker, user, formats, cads, time.GetUtcNow().UtcDateTime);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var now = time.GetUtcNow().UtcDateTime;
            var job = await db.Jobs
                .Where(j => formats.Contains(j.Format) && cads.Contains(j.Document!.CadSystem)
                            && (j.Status == JobStatus.Queued || (j.Status == JobStatus.Running && j.LeaseUntilUtc < now)))
                .OrderBy(j => j.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);
            if (job is null) return null;

            if (job.Status == JobStatus.Running && job.Attempts >= options.Value.MaxAttempts)
            {
                job.Status = JobStatus.Failed;
                job.FinishedAtUtc = now;
                job.Message = $"Worker {job.Worker} hat sich nicht zurückgemeldet ({job.Attempts} Versuche).";
                job.Revision++;
                await TrySaveAsync(ct);
                continue;
            }

            job.Status = JobStatus.Running;
            job.Worker = worker;
            job.Attempts++;
            job.StartedAtUtc = now;
            job.LeaseUntilUtc = now.AddMinutes(options.Value.LeaseMinutes);
            job.Message = null;
            job.Revision++;
            if (!await TrySaveAsync(ct)) continue;   // ein anderer Worker war schneller

            return await BuildWorkAsync(job, ct);
        }
        return null;
    }

    private async Task<bool> TrySaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Wurzeldatei und alle referenzierten Dateien "wie gespeichert" (rekursiv), dazu die Stempelangaben.</summary>
    private async Task<JobWork> BuildWorkAsync(Job job, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Project).FirstAsync(d => d.Id == job.DocumentId, ct);
        var root = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.DocumentId == job.DocumentId && v.VersionNumber == job.VersionNumber, ct);

        var files = new List<WorkFile>();
        var indexOf = new Dictionary<Guid, int>();
        var references = new List<WorkReference>();
        var queue = new Queue<Guid>();
        indexOf[root.Id] = 0;
        // jede Datei unter dem Namen, den sie in genau dieser Version hatte (nach Umbenennen findet ein alter Stand so seine Kinder)
        files.Add(new WorkFile(0, root.FolderPath ?? doc.FolderPath, root.FileName ?? doc.FileName, root.BlobHash, root.VersionNumber, true));
        queue.Enqueue(root.Id);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            var children = await (
                    from r in db.VersionReferences.AsNoTracking()
                    where r.ParentVersionId == parent
                    join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                    join cd in db.Documents on cv.DocumentId equals cd.Id
                    select new { cv.Id, FolderPath = cv.FolderPath ?? cd.FolderPath, FileName = cv.FileName ?? cd.FileName, cv.BlobHash, cv.VersionNumber })
                .ToListAsync(ct);
            foreach (var c in children)
            {
                if (!indexOf.TryGetValue(c.Id, out var index))
                {
                    index = files.Count;
                    indexOf[c.Id] = index;
                    files.Add(new WorkFile(index, c.FolderPath, c.FileName, c.BlobHash, c.VersionNumber, false));
                    queue.Enqueue(c.Id);
                }
                references.Add(new WorkReference(indexOf[parent], index));
            }
        }

        var released = root.ReleasedRevision is not null;
        var revision = root.ReleasedRevision ?? doc.Revision;
        return new JobWork(job.Id, job.Format, doc.Id, doc.Number, doc.FolderPath, doc.FileName, root.VersionNumber, revision, released,
            released ? doc.ReleasedAtUtc : null, released ? doc.ReleasedBy : null,
            TargetFileName(doc.FileName, job.Format, released, revision, root.VersionNumber), files, references,
            ProjectSettings.IsColorPdf(doc.Project?.Attributes),
            ProjectSettings.IsOrderFolderCopy(doc.Project?.Attributes) && job.Format != DerivativeFormat.Preview,   // Vorschau bleibt im PDM
            ProjectSettings.ResolveSubfolder(ProjectSettings.OrderSubfolder(doc.Project?.Attributes), job.Format),
            ProjectSettings.IsPdfFooter(doc.Project?.Attributes),
            DrawingNumbers.IsCentral(doc.FileName, job.Format));
    }

    /// <summary>Ergebnis eines Auftrags uebernehmen. Vorschau-Auftraege haengen das Bild an die Version und liefern null.</summary>
    public async Task<Derivative?> CompleteAsync(Guid jobId, JobResult result, string user, CancellationToken ct)
    {
        var job = await RunningJobAsync(jobId, ct);
        if (!await db.FileBlobs.AnyAsync(b => b.Hash == result.BlobHash, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.MissingBlobs, "Ergebnis fehlt im Tresor. Bitte zuerst hochladen.", [result.BlobHash]);
        }
        var doc = await db.Documents.FirstAsync(d => d.Id == job.DocumentId, ct);
        var version = await db.DocumentVersions.FirstAsync(v => v.DocumentId == job.DocumentId && v.VersionNumber == job.VersionNumber, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (job.Format == DerivativeFormat.Preview)
        {
            // Zusatzinformation zur Version wie beim Einchecken - kein neuer Stand, keine Ableitung
            version.PreviewHash = result.BlobHash;
            if (doc.LatestVersion == job.VersionNumber) doc.LatestPreviewHash = result.BlobHash;
            // Bilder je Blatt (0.50.0): nur Blaetter, die es in dieser Version gibt, und nur Bilder, die im Tresor liegen
            if (result.Sheets is { Count: > 0 } sheetPreviews)
            {
                var hashes = sheetPreviews.Select(s => s.BlobHash).Distinct().ToList();
                var stored = await db.FileBlobs.Where(b => hashes.Contains(b.Hash)).Select(b => b.Hash).ToListAsync(ct);
                var missing = hashes.Except(stored).ToList();
                if (missing.Count > 0)
                {
                    throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.MissingBlobs, "Blattbilder fehlen im Tresor. Bitte zuerst hochladen.", missing);
                }
                var sheets = await db.DocumentSheets.Where(s => s.DocumentVersionId == version.Id).ToListAsync(ct);
                foreach (var p in sheetPreviews)
                {
                    if (sheets.FirstOrDefault(s => s.SheetIndex == p.Index) is { } sheet) sheet.PreviewHash = p.BlobHash;
                }
            }
            job.Status = JobStatus.Done;
            job.FinishedAtUtc = now;
            job.Message = result.Message;
            job.Revision++;
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user, Action = "PreviewAdded", DocumentId = doc.Id,
                Details = $"{doc.Number} {doc.FileName} Version {job.VersionNumber}: Vorschaubild nachgereicht (Worker {job.Worker})",
            });
            await db.SaveChangesAsync(ct);
            return null;
        }
        var derivative = new Derivative
        {
            Id = Guid.NewGuid(),
            DocumentId = job.DocumentId,
            VersionNumber = job.VersionNumber,
            Revision = version.ReleasedRevision ?? doc.Revision,
            Released = version.ReleasedRevision is not null,
            Format = job.Format,
            FileName = Path.GetFileName(result.FileName),
            BlobHash = result.BlobHash,
            Size = result.Size,
            CreatedAtUtc = now,
            CreatedBy = job.CreatedBy,
            Generator = result.Generator,
            JobId = job.Id,
        };
        db.Derivatives.Add(derivative);
        // 0.51.0: weitere Ableitungen aus demselben Auftrag ("PDF je Blatt" neben der Gesamt-PDF)
        foreach (var extra in result.Extras ?? [])
        {
            if (!(job.Format == DerivativeFormat.Pdf && extra.Format == DerivativeFormat.PdfSheets || job.Format == DerivativeFormat.Step && extra.Format == DerivativeFormat.Mesh))
            {
                throw PdmException.BadRequest($"{extra.Format} kann nicht zusammen mit {job.Format} abgegeben werden.");
            }
            if (!await db.FileBlobs.AnyAsync(b => b.Hash == extra.BlobHash, ct))
            {
                throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.MissingBlobs, "Ergebnis fehlt im Tresor. Bitte zuerst hochladen.", [extra.BlobHash]);
            }
            db.Derivatives.Add(new Derivative
            {
                Id = Guid.NewGuid(), DocumentId = job.DocumentId, VersionNumber = job.VersionNumber, Revision = derivative.Revision,
                Released = derivative.Released, Format = extra.Format, FileName = Path.GetFileName(extra.FileName), BlobHash = extra.BlobHash,
                Size = extra.Size, CreatedAtUtc = now, CreatedBy = job.CreatedBy, Generator = result.Generator, JobId = job.Id,
            });
        }
        job.Status = JobStatus.Done;
        job.FinishedAtUtc = now;
        job.DerivativeId = derivative.Id;
        job.Message = result.Message is { Length: > 3900 } m ? m[..3900] + " …" : result.Message;   // jobs.Message hat 4000 Zeichen (PostgreSQL prueft das)
        job.Revision++;
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = now, User = user, Action = "Derived", DocumentId = doc.Id,
            Details = $"{doc.Number} {doc.FileName} Version {job.VersionNumber}: {derivative.FileName} ({result.Generator}, Worker {job.Worker})",
        });
        await db.SaveChangesAsync(ct);
        return derivative;
    }

    public async Task FailAsync(Guid jobId, JobFailure failure, CancellationToken ct)
    {
        var job = await RunningJobAsync(jobId, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var retry = failure.Retry && job.Attempts < options.Value.MaxAttempts;
        job.Status = retry ? JobStatus.Queued : JobStatus.Failed;
        job.FinishedAtUtc = retry ? null : now;
        job.LeaseUntilUtc = null;
        job.Message = failure.Message.Length > 3900 ? failure.Message[..3900] : failure.Message;
        job.Revision++;
        await db.SaveChangesAsync(ct);
        log.LogWarning("Auftrag {Job} {Result}: {Message}", jobId, retry ? "wird wiederholt" : "fehlgeschlagen", failure.Message);
    }

    private async Task<Job> RunningJobAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct) ?? throw PdmException.NotFound("Auftrag nicht gefunden.");
        if (job.Status != JobStatus.Running)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition, $"Auftrag ist nicht in Arbeit (Status {job.Status}).");
        }
        return job;
    }

    // ------------------------------------------------------------------ Abfragen

    public async Task<List<JobInfo>> JobsAsync(Guid? documentId, bool openOnly, int take, CancellationToken ct, JobStatus? status = null)
    {
        var query = db.Jobs.AsNoTracking().Include(j => j.Document).AsQueryable();
        if (documentId is not null) query = query.Where(j => j.DocumentId == documentId);
        if (openOnly) query = query.Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running);
        if (status is not null) query = query.Where(j => j.Status == status);
        var jobs = await query.OrderByDescending(j => j.CreatedAtUtc).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
        return jobs.Select(ToInfo).ToList();
    }

    public static JobInfo ToInfo(Job j) => new(j.Id, j.DocumentId, j.Document?.Number ?? "", j.Document?.FileName ?? "", j.VersionNumber, j.Format, j.Trigger,
        j.Status, j.CreatedBy, j.CreatedAtUtc, j.StartedAtUtc, j.FinishedAtUtc, j.Worker, j.Attempts, j.Message, j.DerivativeId);

    public async Task<List<DerivativeInfo>> DerivativesAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var latestReleased = await db.DocumentVersions.Where(v => v.DocumentId == documentId && v.VersionNumber == doc.LatestVersion)
            .Select(v => v.ReleasedRevision).FirstOrDefaultAsync(ct);
        var list = await db.Derivatives.AsNoTracking().Where(d => d.DocumentId == documentId).OrderByDescending(d => d.CreatedAtUtc).ToListAsync(ct);
        var newestPerFormat = list.GroupBy(d => d.Format).ToDictionary(g => g.Key, g => g.First().Id);
        return list.Select(d => new DerivativeInfo(d.Id, d.DocumentId, d.VersionNumber, d.Revision, d.Released, d.Format, d.FileName, d.BlobHash, d.Size,
                d.CreatedAtUtc, d.CreatedBy, d.Generator,
                Current: newestPerFormat[d.Format] == d.Id && d.VersionNumber == doc.LatestVersion && d.Released == (latestReleased is not null)))
            .ToList();
    }

    private async Task<Dictionary<Guid, DocumentVersion>> LatestVersionsAsync(List<Document> docs, CancellationToken ct)
    {
        var ids = docs.Select(d => d.Id).ToList();
        return await db.DocumentVersions.Where(v => ids.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v, d.LatestVersion })
            .Where(x => x.v.VersionNumber == x.LatestVersion)
            .Select(x => x.v)
            .ToDictionaryAsync(v => v.DocumentId, ct);
    }
}
