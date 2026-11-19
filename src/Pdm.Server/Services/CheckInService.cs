using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Storage;

namespace Pdm.Server.Services;

/// <summary>
/// Transaktionales Einchecken (Konzept §4.1 Punkt 2 und §6): Alle Dateien eines Check-ins werden in EINER
/// Datenbanktransaktion uebernommen. Inhalte müssen vorher in den Tresor geladen sein. Unveraenderte
/// Dateien (gleicher Hash wie die letzte Version) erzeugen keine neue Version.
/// </summary>
public sealed class CheckInService(PdmDbContext db, NumberService numbers, ProjectService projects, ArticleService articles,
    StructureService structure, ClassService classes, ProjectAccess access, TimeProvider time,
    ILogger<CheckInService> log, DerivativeService derivatives)
{
    public const int MaxFilesPerCheckIn = 5000;
    private const int MaxAttempts = 5;

    public async Task<CheckInResult> CheckInAsync(CheckInRequest request, string user, CancellationToken ct)
    {
        Validate(request);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CheckInOnceAsync(request, user, ct);
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbConflict.IsConflict(ex))
            {
                // Paralleler Check-in derselben Dokumente oder Nummernkreis-Konflikt: neu laden und wiederholen.
                log.LogInformation("Check-in-Konflikt (Versuch {Attempt}), wiederhole: {Message}", attempt, ex.Message);
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, ct);
            }
        }
    }

    private async Task<CheckInResult> CheckInOnceAsync(CheckInRequest request, string user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var checkInId = Guid.NewGuid();

        // ---- 1. Alle Inhalte müssen im Tresor registriert sein (vorher per PUT /api/blobs hochgeladen)
        var hashes = request.Files.Select(f => f.BlobHash)
            .Concat(request.Files.Where(f => f.PreviewHash is not null).Select(f => f.PreviewHash!))
            .Distinct().ToList();
        var blobs = await db.FileBlobs.Where(b => hashes.Contains(b.Hash)).ToDictionaryAsync(b => b.Hash, ct);
        var missing = hashes.Where(h => !blobs.ContainsKey(h)).ToList();
        if (missing.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.MissingBlobs,
                $"{missing.Count} Inhalt(e) fehlen im Tresor. Bitte zuerst hochladen.", missing);
        }
        var sizeMismatch = request.Files.Where(f => blobs[f.BlobHash].Size != f.Size)
            .Select(f => $"{f.FileName}: gemeldet {f.Size} Bytes, im Tresor {blobs[f.BlobHash].Size} Bytes").ToList();
        if (sizeMismatch.Count > 0) throw PdmException.BadRequest("Dateigröße passt nicht zum Inhalt.", sizeMismatch);

        // ---- 2. Vorhandene Dokumente laden, Sperren prüfen
        var keyOf = request.Files.ToDictionary(f => f.ClientId, f => Document.MakePathKey(f.FolderPath, f.FileName));
        var keys = keyOf.Values.ToList();
        var documents = await db.Documents.Where(d => keys.Contains(d.PathKey)).ToDictionaryAsync(d => d.PathKey, ct);

        var lockedByOthers = documents.Values
            .Where(d => d.LockedBy is not null && !string.Equals(d.LockedBy, user, StringComparison.OrdinalIgnoreCase))
            .Select(d => $"{d.FolderPath}/{d.FileName} (gesperrt von {d.LockedBy})")
            .ToList();
        if (lockedByOthers.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked,
                "Dokumente sind von anderen Benutzern ausgecheckt.", lockedByOthers);
        }

        var docIds = documents.Values.Select(d => d.Id).ToList();
        var latestVersions = await db.DocumentVersions
            .Where(v => docIds.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v, d.LatestVersion })
            .Where(x => x.v.VersionNumber == x.LatestVersion)
            .Select(x => x.v)
            .ToDictionaryAsync(v => v.DocumentId, ct);

        // ---- 3. Dokumente und Versionen anlegen
        var sheetPreviews = new List<(Document Doc, DocumentVersion Version, int SheetCount)>();   // 0.50.0: Bild je Blatt
        var resolved = new Dictionary<string, (Document Doc, DocumentVersion Version, bool Created, bool NewVersion)>(StringComparer.Ordinal);
        var notEditable = new List<string>();
        var notes = new List<string>();
        var projectCache = new Dictionary<string, Project?>(StringComparer.Ordinal);
        foreach (var file in request.Files)
        {
            var key = keyOf[file.ClientId];
            var created = false;
            // 0.69.0: Dieselbe Datei mit EN-Nummer liegt an zwei Stellen auf der Platte (Kopie in einem anderen
            // Auftragsordner). Die Nummer gehoert zu genau einem Dokument: Der Check-in nimmt die Kopie nicht als
            // neues Dokument auf, sondern verweist auf das bekannte - sonst gaebe es die Bauteilnummer zweimal, und
            // der ganze Check-in wuerde abgelehnt (Praxistest 25033, Kran_Schallschutzwand).
            if (!documents.ContainsKey(key) && await KnownElsewhereAsync(file, ct) is { } known)
            {
                var latestKnown = await db.DocumentVersions
                    .FirstOrDefaultAsync(v => v.DocumentId == known.Id && v.VersionNumber == known.LatestVersion, ct);
                if (latestKnown is not null)
                {
                    notes.Add($"{file.FileName}: im PDM als {known.Number} unter „{known.FolderPath}“ geführt. Die Datei in "
                              + $"„{Document.NormalizeFolder(file.FolderPath)}“ ist eine Kopie und wurde nicht eingecheckt"
                              + (latestKnown.BlobHash == file.BlobHash ? "." : " – ihr Inhalt weicht vom eingecheckten Stand ab."));
                    resolved[file.ClientId] = (known, latestKnown, false, false);
                    continue;
                }
            }
            if (!documents.TryGetValue(key, out var doc))
            {
                doc = new Document
                {
                    Id = Guid.NewGuid(),
                    Number = await numbers.ReserveInTransactionAsync(NumberService.DocumentKey, ct),
                    FolderPath = Document.NormalizeFolder(file.FolderPath),
                    FileName = file.FileName.Trim(),
                    PathKey = key,
                    CadSystem = file.CadSystem,
                    Kind = file.Kind,
                    CreatedAtUtc = now,
                    CreatedBy = user,
                };
                db.Documents.Add(doc);
                documents[key] = doc;
                created = true;
            }

            // Projektzuordnung ueber den Auftragsordner (auch fuer Dokumente, die vor dem Projekt eingecheckt wurden)
            doc.ProjectId ??= (await projects.FindForFolderAsync(doc.FolderPath, projectCache, ct))?.Id;

            if (latestVersions.TryGetValue(doc.Id, out var latest) && latest.BlobHash == file.BlobHash)
            {
                // Unveraendert. Vorschaubild darf nachgereicht werden: Es ist Zusatzinformation, kein Dateiinhalt.
                if (file.PreviewHash is not null && latest.PreviewHash is null)
                {
                    latest.PreviewHash = file.PreviewHash;
                    doc.LatestPreviewHash = file.PreviewHash;
                }
                // Blaetter ebenso (z. B. Zeichnung vor E3 eingecheckt)
                if (file.Sheets is { Count: > 0 } && !await db.DocumentSheets.AnyAsync(s => s.DocumentVersionId == latest.Id, ct))
                {
                    AddSheets(latest.Id, file.Sheets);
                }
                resolved[file.ClientId] = (doc, latest, false, false);
                continue;
            }

            if (doc.State != LifecycleState.InWork)
            {
                // Freigegebenes/zu Pruefendes ist schreibgeschuetzt: erst "Neuer Index" (Revise) bzw. "Zurueckweisen" (Reject)
                notEditable.Add($"{doc.Number} {doc.FolderPath}/{doc.FileName} ist {Texts.State(doc.State)} (Index {doc.Revision})");
                continue;
            }

            var version = new DocumentVersion
            {
                Id = Guid.NewGuid(),
                DocumentId = doc.Id,
                VersionNumber = doc.LatestVersion + 1,
                FolderPath = doc.FolderPath,
                FileName = doc.FileName,
                BlobHash = file.BlobHash,
                Size = file.Size,
                CreatedBy = user,
                CreatedAtUtc = now,
                Comment = request.Comment,
                CheckInId = checkInId,
                PreviewHash = file.PreviewHash,
                Properties = file.Properties is null
                    ? new Dictionary<string, string>()
                    : new Dictionary<string, string>(file.Properties.ToDictionary(p => p.Key, p => p.Value)),
            };
            doc.LatestVersion = version.VersionNumber;
            doc.LatestPreviewHash = file.PreviewHash;
            doc.CadSystem = file.CadSystem;
            doc.Kind = file.Kind;
            db.DocumentVersions.Add(version);
            if (file.Sheets is { Count: > 0 }) AddSheets(version.Id, file.Sheets);
            sheetPreviews.Add((doc, version, file.Sheets?.Count ?? 0));
            resolved[file.ClientId] = (doc, version, created, true);
        }

        if (notEditable.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                "Geänderte Dateien sind nicht in Arbeit. Für Änderungen an Freigegebenem zuerst einen neuen Index anlegen.", notEditable);
        }

        // ---- 3b. Rechte je Projekt (Team, abgeschlossen): nur was neu entsteht oder eine neue Version bekommt - unveraenderte
        // mitgeschickte Dateien (z. B. Teile aus einem anderen Auftrag) zaehlen nicht
        await access.RequireAsync(resolved.Values.Where(r => (r.Created || r.NewVersion) && r.Doc.ProjectId is not null)
            .Select(r => (r.Doc.ProjectId!.Value, $"{r.Doc.FolderPath}/{r.Doc.FileName}")), user, "Einchecken", ct);

        // ---- 4. Referenzen "wie gespeichert" für alle neuen Versionen
        foreach (var file in request.Files)
        {
            var parent = resolved[file.ClientId];
            if (!parent.NewVersion || file.References is null) continue;
            foreach (var childId in file.References.Distinct(StringComparer.Ordinal))
            {
                db.VersionReferences.Add(new VersionReference
                {
                    Id = Guid.NewGuid(),
                    ParentVersionId = parent.Version.Id,
                    ChildVersionId = resolved[childId].Version.Id,
                });
            }
        }

        // ---- 5. Artikel: jedes Inventor-Modell beschreibt einen Artikel (E8), Sachnummer aus der neuen Version
        await articles.SyncAsync(resolved.Values.Select(r => (r.Doc, r.Version, r.NewVersion)), user, ct);
        await classes.AutoAssignAsync(resolved.Values.Select(r => (r.Doc, r.Version)), ct);     // E11: z. B. Blechteil

        // ---- 5b. Struktur der Baugruppen (E9): fuer neue Versionen; unveraenderte Versionen ohne Struktur bekommen sie nachgereicht
        foreach (var file in request.Files.Where(f => f.Structure is { Count: > 0 }))
        {
            var parent = resolved[file.ClientId];
            if (!parent.NewVersion && await db.StructureItems.AnyAsync(s => s.ParentVersionId == parent.Version.Id, ct)) continue;
            await structure.AddAsync(parent.Doc, parent.Version.Id, file.Structure!, id => resolved[id].Doc, user, ct);
        }

        // ---- 6. Sperren und Protokoll
        foreach (var (doc, version, _, newVersion) in resolved.Values)
        {
            if (request.KeepLocked)
            {
                doc.LockedBy = user;
                doc.LockedAtUtc = now;
            }
            else if (string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
            {
                doc.LockedBy = null;
                doc.LockedAtUtc = null;
            }

            if (newVersion)
            {
                db.AuditEntries.Add(new AuditEntry
                {
                    TimestampUtc = now,
                    User = user,
                    Action = "CheckIn",
                    DocumentId = doc.Id,
                    Details = $"{doc.Number} {doc.FolderPath}/{doc.FileName} -> Version {version.VersionNumber} (Check-in {checkInId:N})",
                });
            }
        }

        await derivatives.EnqueueSheetPreviewsAsync(sheetPreviews, user, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var newCount =resolved.Values.Count(r => r.NewVersion);
        log.LogInformation("Check-in {CheckInId} von {User}: {Files} Dateien, {New} neue Versionen", checkInId, user, request.Files.Count, newCount);

        return new CheckInResult(checkInId, request.Files
            .Select(f =>
            {
                var r = resolved[f.ClientId];
                return new CheckInResultFile(f.ClientId, r.Doc.Id, r.Doc.Number, r.Version.VersionNumber, r.Created, r.NewVersion);
            })
            .ToList(), notes.Count == 0 ? null : notes);
    }

    /// <summary>
    /// Dokument, das diese Datei mit EN-Nummer im PDM schon ist - unter einem anderen Pfad (0.69.0). Eine Nummer aus
    /// dem EN-Kreis gehoert zu genau einer Datei; taucht sie an zweiter Stelle auf, ist das eine Kopie auf der Platte.
    /// Nur Bauteile, Baugruppen und Inventor-Zeichnungen tragen solche Nummern.
    /// </summary>
    private async Task<Document?> KnownElsewhereAsync(CheckInFile file, CancellationToken ct)
    {
        if (!PartNumbers.IsNumbered(file.FileName) || PartNumbers.FromDrawingFileName(file.FileName) is null) return null;
        var name = file.FileName.Trim().ToUpperInvariant();
        return await db.Documents.FirstOrDefaultAsync(d => d.FileName.ToUpper() == name, ct);
    }

    private void AddSheets(Guid versionId, IReadOnlyList<SheetInfo> sheets)
    {
        foreach (var s in sheets)
        {
            db.DocumentSheets.Add(new DocumentSheet
            {
                Id = Guid.NewGuid(),
                DocumentVersionId = versionId,
                SheetIndex = s.Index,
                Name = s.Name.Trim(),
                Attributes = s.Attributes is null ? new() : s.Attributes.ToDictionary(a => a.Key, a => a.Value),
            });
        }
    }

    private static void Validate(CheckInRequest request)
    {
        if (request.Files is null || request.Files.Count == 0) throw PdmException.BadRequest("Der Check-in enthält keine Dateien.");
        if (request.Files.Count > MaxFilesPerCheckIn) throw PdmException.BadRequest($"Höchstens {MaxFilesPerCheckIn} Dateien je Check-in.");

        var errors = new List<string>();
        var clientIds = new HashSet<string>(StringComparer.Ordinal);
        var pathKeys = new HashSet<string>(StringComparer.Ordinal);
        var invalidChars = Path.GetInvalidFileNameChars();

        foreach (var f in request.Files)
        {
            if (string.IsNullOrWhiteSpace(f.ClientId)) { errors.Add("Datei ohne ClientId."); continue; }
            if (!clientIds.Add(f.ClientId)) errors.Add($"ClientId doppelt: {f.ClientId}");
            if (string.IsNullOrWhiteSpace(f.FileName) || f.FileName.IndexOfAny(invalidChars) >= 0) errors.Add($"Ungültiger Dateiname: '{f.FileName}'");
            if (f.FolderPath is null || f.FolderPath.Contains("..")) errors.Add($"Ungültiger Ordner bei {f.FileName}: '{f.FolderPath}'");
            if (!BlobHash.IsValid(f.BlobHash)) errors.Add($"Ungültiger Hash bei {f.FileName}: '{f.BlobHash}'");
            if (f.PreviewHash is not null && !BlobHash.IsValid(f.PreviewHash)) errors.Add($"Ungültiger Vorschau-Hash bei {f.FileName}");
            if (f.Size < 0) errors.Add($"Negative Größe bei {f.FileName}");
            if (f.Sheets is not null)
            {
                if (f.Sheets.Any(s => s is null || string.IsNullOrWhiteSpace(s.Name) || s.Index < 1)) errors.Add($"Ungültiges Blatt bei {f.FileName}");
                else if (f.Sheets.Select(s => s.Index).Distinct().Count() != f.Sheets.Count) errors.Add($"Blattnummer doppelt bei {f.FileName}");
            }
            if (f.FileName is not null && f.FolderPath is not null && !pathKeys.Add(Document.MakePathKey(f.FolderPath, f.FileName)))
            {
                errors.Add($"Datei doppelt im Check-in: {f.FolderPath}/{f.FileName}");
            }
        }

        foreach (var f in request.Files.Where(f => f.References is not null))
        {
            foreach (var r in f.References!)
            {
                if (r == f.ClientId) errors.Add($"{f.FileName} referenziert sich selbst.");
                else if (!clientIds.Contains(r)) errors.Add($"{f.FileName} referenziert '{r}', die nicht im Check-in enthalten ist.");
            }
        }

        foreach (var f in request.Files.Where(f => f.Structure is not null))
        {
            foreach (var s in f.Structure!)
            {
                if (s is null || new object?[] { s.Child, s.Library, s.Part }.Count(x => x is not null) != 1) errors.Add($"Strukturposition bei {f.FileName}: genau ein Kind (Datei, Bibliotheksteil oder Szenenteil) angeben.");
                else if (s.Part is not null && (string.IsNullOrWhiteSpace(s.Part.Position) || f.CadSystem != CadSystem.HiCad)) errors.Add($"Szenenteil ohne Position oder nicht in einer HiCAD-Szene bei {f.FileName}.");
                else if (s.Within is not null && (s.Child is not null || f.CadSystem != CadSystem.HiCad)) errors.Add($"Baugruppe innerhalb der Szene (Within) nur für Szenen- und Normteile einer HiCAD-Szene bei {f.FileName}.");
                else if (s.Child == f.ClientId) errors.Add($"{f.FileName} enthält sich selbst.");
                else if (s.Child is not null && !clientIds.Contains(s.Child)) errors.Add($"{f.FileName} enthält '{s.Child}', die nicht im Check-in enthalten ist.");
                else if (s.Library is not null && LibraryParts.NormalizeKey(s.Library.Key).Length == 0) errors.Add($"Bibliotheksteil ohne Schlüssel bei {f.FileName}.");
                else if (s.Occurrences < 0 || s.Quantity < 0) errors.Add($"Negative Menge bei {f.FileName}.");
            }
        }

        if (errors.Count > 0) throw PdmException.BadRequest("Der Check-in ist ungültig.", errors);
    }
}
