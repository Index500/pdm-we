using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>
/// Welches 3D-Modell (STEP) die 3D-Ansicht im Explorer zeigt. <see cref="Key"/> bestimmt den Ablageordner im
/// Temp-Verzeichnis und ob die Ansicht neu laden muss. <see cref="Banner"/>: Hinweis "veraltet", sonst null.
/// <see cref="ZUp"/>: HiCAD-Modelle stehen mit Z nach oben, Inventor-Modelle mit Y.
/// </summary>
public sealed record ModelChoice(string Key, string BlobHash, string FileName, long Size, string Info, string? Banner, bool ZUp)
{
    /// <summary>Ab dieser Groesse erst auf Knopfdruck laden (der Browser braucht dafuer viel Speicher und Zeit).</summary>
    public const long LargeFile = 80L * 1024 * 1024;

    public bool IsLarge => Size > LargeFile;

    /// <summary>Ab hier reicht der Speicher der Ansicht voraussichtlich nicht (Praxistest: 586 MB brach nach 7 min ab, 0.54.1).</summary>
    public const long TooLargeFile = 300L * 1024 * 1024;

    public bool IsTooLarge => Size > TooLargeFile;

    /// <summary>Dokumentarten, aus denen ein STEP entstehen kann (Teil, Baugruppe, HiCAD-Szene).</summary>
    public static bool CanHaveModel(DocumentSummary doc) =>
        doc.Kind is DocumentKind.Part or DocumentKind.Assembly || doc.Kind == DocumentKind.Scene && doc.CadSystem == CadSystem.HiCad;

    /// <summary>
    /// Modell, das eine Zeichnung darstellt (Version 0.49.0): aus ihren Zielen vom Typ "Zeichnung zu Modell" die erste
    /// Baugruppe, sonst das erste Teil. Null, wenn keins bekannt ist.
    /// </summary>
    public static DocumentSummary? MainModel(IEnumerable<RelationInfo> targets)
    {
        var models = targets.Where(t => t.Type == RelationType.Drawing && t.Document is { Kind: DocumentKind.Part or DocumentKind.Assembly })
            .Select(t => t.Document!).ToList();
        return models.FirstOrDefault(m => m.Kind == DocumentKind.Assembly) ?? models.FirstOrDefault();
    }

    public static bool IsStepFile(string fileName) =>
        fileName.EndsWith(".stp", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".step", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Eine STEP-Datei als Dokument zeigt sich selbst (neueste Version). Sonst die beste STEP-Ableitung:
    /// aktuelle vor veralteten, dann die neueste Version. Ohne STEP: null.
    /// </summary>
    public static ModelChoice? Pick(DocumentSummary doc, IEnumerable<DerivativeInfo> derivatives, string? latestBlobHash, long latestSize = 0)
    {
        var zUp = doc.CadSystem == CadSystem.HiCad;
        if (IsStepFile(doc.FileName) && latestBlobHash is not null)
            return new ModelChoice("v-" + latestBlobHash, latestBlobHash, doc.FileName, latestSize, $"STEP-Dokument · Version {doc.LatestVersion}", null, zUp);

        var best = derivatives.Where(d => d.Format == DerivativeFormat.Step && IsStepFile(d.FileName))
            .OrderByDescending(d => d.Current).ThenByDescending(d => d.Version).ThenByDescending(d => d.CreatedAtUtc)
            .FirstOrDefault();
        if (best is null) return null;

        var source = $"Version {best.Version}" + (best.Released ? $", Index {best.Revision}" : "");
        var banner = best.Current ? null
            : $"Veraltet: Das Modell zeigt {source}, aktuell ist Version {doc.LatestVersion}" +
              (doc.Revision is { Length: > 0 } r && r != best.Revision ? $", Index {r}" : "") + ". Ein neues erzeugt „STEP erzeugen“.";
        // 0.55.0: leichte "3D-Ansicht" (STL/GLB) desselben Stands bevorzugen - grosse Hallen gehen nur so
        if (MeshFor(best, derivatives) is { } mesh)
        {
            var meshInfo = $"3D-Ansicht {mesh.FileName} · aus {source} · erzeugt {mesh.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm} · {mesh.Size / 1024.0 / 1024.0:0.0} MB" +
                           $" (STEP {best.Size / 1024.0 / 1024.0:0.0} MB)";
            return new ModelChoice("m-" + mesh.Id.ToString("N"), mesh.BlobHash, mesh.FileName, mesh.Size, meshInfo, banner, zUp);
        }
        var info = $"{best.FileName} · aus {source} · erzeugt {best.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm} · {best.Size / 1024.0 / 1024.0:0.0} MB";
        return new ModelChoice("d-" + best.Id.ToString("N"), best.BlobHash, best.FileName, best.Size, info, banner, zUp);
    }

    /// <summary>„3D-Ansicht“ (Netz) zum STEP: gleiche Version, gleicher Index und Freigabestand, die neueste.</summary>
    public static DerivativeInfo? MeshFor(DerivativeInfo step, IEnumerable<DerivativeInfo> derivatives) =>
        derivatives.Where(d => d.Format == DerivativeFormat.Mesh && d.Version == step.Version && d.Released == step.Released && d.Revision == step.Revision
                               && (d.FileName.EndsWith(".stl", StringComparison.OrdinalIgnoreCase) || d.FileName.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(d => d.CreatedAtUtc).FirstOrDefault();
}
