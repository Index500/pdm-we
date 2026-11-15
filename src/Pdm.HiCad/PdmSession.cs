using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISD.CAD.Contexts;
using ISD.CAD.Data;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.HiCad;

/// <summary>Eine Zeile im PDM-Fenster: Feld, Wert im PDM, Wert in der offenen Szene.</summary>
internal sealed record FieldRow(string Label, string? Pdm, string? InScene, bool Same);

/// <summary>Stand der offenen Szene gegenueber dem PDM.</summary>
internal sealed class SceneStatus
{
    public string? Path { get; set; }

    public string? WorkspaceRoot { get; set; }

    public string? FolderPath { get; set; }

    public WorkspaceEntry? Entry { get; set; }

    /// <summary>Datei auf der Platte = neueste Version im PDM (null: nicht ermittelt).</summary>
    public bool? FileIsLatest { get; set; }

    public bool Modified { get; set; }

    public TransferPlan? Plan { get; set; }

    public List<FieldRow> Fields { get; } = new();

    /// <summary>Warum nichts geht (keine Szene, ausserhalb des Arbeitsbereichs ...).</summary>
    public string? Problem { get; set; }
}

/// <summary>
/// Logik des PDM-Plugins (E7). Alle Methoden laufen auf dem HiCAD-Thread; die Serveraufrufe werden abgewartet, ohne den
/// Thread zu blockieren (Fortsetzung wieder auf dem HiCAD-Thread).
/// </summary>
internal sealed class PdmSession(UnconstrainedContext context, PdmClient client)
{
    private IReadOnlyList<FieldDefinitionInfo>? _definitions;

    public PdmClient Client { get; } = client;

    public async Task<SceneStatus> RefreshAsync()
    {
        var status = new SceneStatus();
        var scene = SceneAccess.ActiveScene(context);
        if (scene is null) { status.Problem = "Keine Szene geöffnet."; return status; }
        status.Modified = SafeModified(scene);
        status.Path = SceneAccess.FilePath(scene);
        if (status.Path is null) { status.Problem = "Szene ist noch nicht gespeichert."; return status; }
        if (!Locate(status)) return status;

        var orderFolder = status.FolderPath!.Split('/')[0];
        var entries = await Client.GetWorkspaceAsync(orderFolder);
        status.Entry = entries.FirstOrDefault(e => string.Equals(e.FolderPath, status.FolderPath, StringComparison.OrdinalIgnoreCase)
                                                   && string.Equals(e.FileName, System.IO.Path.GetFileName(status.Path), StringComparison.OrdinalIgnoreCase));
        if (status.Entry is null) return status;

        var path = status.Path;
        var hash = await Task.Run(() => FileHash.Sha256(path));
        status.FileIsLatest = string.Equals(hash, status.Entry.BlobHash, StringComparison.OrdinalIgnoreCase);
        status.Plan = (await Client.GetTransferPlanAsync(new[] { status.Entry.DocumentId }, writer: CadSystem.HiCad)).FirstOrDefault();
        if (status.Plan is not null)
        {
            foreach (var v in status.Plan.Values.Where(v => !RevisionTable.IsKey(v.Key, out _)))
            {
                var current = Current(scene, v);
                status.Fields.Add(new FieldRow(v.Label, v.Value, current, string.Equals((current ?? "").Trim(), v.Value.Trim(), StringComparison.Ordinal)));
            }
            status.Fields.AddRange(RevisionRows(scene, status.Plan.Values));
        }
        return status;
    }

    /// <summary>Indextabelle im Panel: eine Zeile je Tabellenzeile (Index · Datum · Änderung · Name), leere Zeilen weglassen.</summary>
    private static IEnumerable<FieldRow> RevisionRows(Scene scene, IEnumerable<TransferValue> values)
    {
        foreach (var row in values.Where(v => RevisionTable.IsKey(v.Key, out _)).GroupBy(v => { RevisionTable.IsKey(v.Key, out var r); return r; }))
        {
            var cells = row.OrderBy(v => v.Key, StringComparer.Ordinal).ToList();
            var pdm = string.Join(" · ", cells.Select(c => c.Value.Trim()).Where(s => s.Length > 0));
            var inScene = string.Join(" · ", cells.Select(c => (SceneAccess.Get(scene.AttributeSet, c.Name) ?? "").Trim()).Where(s => s.Length > 0));
            if (pdm.Length == 0 && inScene.Length == 0) continue;
            yield return new FieldRow("Indextabelle " + row.Key, pdm.Length == 0 ? "(leer)" : pdm, inScene, string.Equals(pdm, inScene, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// PDM-Werte in die offene Szene schreiben und die Schriftkoepfe neu ausfuellen. <paramref name="forSubmit"/>: mit dem
    /// kommenden Index (Entscheidung 14). Liefert die Zahl geaenderter Werte.
    /// </summary>
    public async Task<(int Changed, int Sheets)> ApplyFieldsAsync(SceneStatus status, bool forSubmit, string? changeNote = null)
    {
        var scene = SceneAccess.ActiveScene(context) ?? throw new InvalidOperationException("Keine Szene geöffnet.");
        if (status.Entry is null) throw new InvalidOperationException("Die Szene ist noch nicht im PDM. Bitte zuerst einchecken.");
        var plan = (await Client.GetTransferPlanAsync(new[] { status.Entry.DocumentId }, forSubmit: forSubmit, writer: CadSystem.HiCad, changeNote: changeNote)).Single();
        if (!plan.Allowed) throw new InvalidOperationException(plan.Reason ?? "Übernehmen nicht möglich.");

        var changed = 0;
        var sheets = SceneAccess.Sheets(scene);
        foreach (var v in plan.Values)
        {
            if (v.PropertySet == HiCadTarget.Scene)
            {
                changed += SetIfDifferent(scene.AttributeSet, v.Name, v.Value);
                continue;
            }
            var target = v.PropertySet.StartsWith(HiCadTarget.Sheet + ":", StringComparison.Ordinal) ? v.PropertySet.Substring(HiCadTarget.Sheet.Length + 1) : null;
            foreach (var sheet in sheets.Where(s => target is null || string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase)))
            {
                changed += SetIfDifferent(sheet.Sheet.AttributeSet, v.Name, v.Value);
            }
        }
        var sheetAttributes = (await DefinitionsAsync())
            .Select(d => HiCadTarget.AttributeOf(d.HiCadTarget, HiCadTarget.Sheet))
            .Where(a => a is not null).Select(a => a!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var filled = SceneAccess.FillTitleBlocks(scene, sheetAttributes, ClientSettings.TitleBlockMapForPdm());
        PluginLog.Info($"Felder übernommen: {plan.Number} {changed} Wert(e), {filled} Schriftkopf/-köpfe" + (forSubmit ? " (Zur Prüfung)" : ""));
        return (changed, filled);
    }

    /// <summary>Szene speichern (falls geaendert) und als neue Version einchecken - mit Szenenattributen und Blaettern.</summary>
    public async Task<CheckInSummary> CheckInAsync(SceneStatus status, string? comment = null)
    {
        var scene = SceneAccess.ActiveScene(context) ?? throw new InvalidOperationException("Keine Szene geöffnet.");
        if (status.Path is null || status.WorkspaceRoot is null) throw new InvalidOperationException(status.Problem ?? "Szene liegt nicht im Arbeitsbereich.");
        if (SafeModified(scene))
        {
            scene.Save();
            PluginLog.Info("Szene gespeichert: " + status.Path);
        }
        var properties = SceneAccess.Attributes(scene.AttributeSet, forPdm: true);
        properties[PdmPropertyNames.SheetMetalCount] = ScenePartReader.CountSheetMetal(scene, PluginLog.Info).ToString();   // E7f: DXF-Abwicklungen
        var sheets = SceneAccess.SheetInfos(scene);
        var builder = new CheckInBuilder(status.WorkspaceRoot)
            .AddFile(status.Path, CadSystem.HiCad, DocumentKind.Scene, properties, previewPng: SceneAccess.Preview(), sheets: sheets.Count > 0 ? sheets : null);
        // Teile der Szene als Stueckliste und Artikel (Entscheidung 15)
        var parts = ScenePartReader.Read(scene, PluginLog.Info);
        foreach (var p in parts)
        {
            if (p.Standard) builder.AddLibraryPart(status.Path, new LibraryPart(p.Name, ArticleKind.StandardPart, p.Name, p.Name), p.Count, BomStructure.Normal, p.Position, p.Count, within: p.Within);
            else builder.AddScenePart(status.Path, new ScenePart(p.Position, p.Kind, p.Name, p.Material, Pdm.Contracts.SceneParts.PartNumber(status.FolderPath, p.Position)), p.Count, within: p.Within);
        }
        PluginLog.Info($"Stückliste: {parts.Count} Position(en), davon {parts.Count(p => p.Standard)} Normteil(e), {parts.Count(p => p.Within is not null)} in Baugruppen");
        var result = await builder.ExecuteAsync(Client, comment);
        PluginLog.Info($"Eingecheckt: {status.Path} -> {string.Join(", ", result.Result.Files.Select(f => f.DocumentNumber + " V" + f.Version))}");
        return result;
    }

    /// <summary>
    /// Zur Pruefung (Entscheidung 14): kommenden Index und Felder in die Szene, Schriftkoepfe, speichern, einchecken, Status.
    /// </summary>
    public async Task<string> SubmitAsync(SceneStatus status, string? comment, string? changeNote = null)
    {
        var (changed, _) = await ApplyFieldsAsync(status, forSubmit: true, changeNote);
        var checkIn = await CheckInAsync(status, comment);
        var id = checkIn.Result.Files.Single().DocumentId;
        var result = await Client.ChangeStateAsync(LifecycleAction.Submit, new[] { id }, comment, changeNote: changeNote);
        var doc = result.Single();
        var index = (await Client.GetFieldsAsync(doc.Id)).FirstOrDefault(f => f.Key == "index")?.Value ?? doc.Revision;
        return $"{doc.Number} ist zur Prüfung gegeben (kommender Index {index} im Plankopf), {changed} Wert(e) in die Szene übernommen.";
    }

    private async Task<IReadOnlyList<FieldDefinitionInfo>> DefinitionsAsync() =>
        _definitions ??= await Client.GetFieldDefinitionsAsync();

    private static int SetIfDifferent(AttributeSet set, string attribute, string value)
    {
        if (string.Equals((SceneAccess.Get(set, attribute) ?? "").Trim(), value.Trim(), StringComparison.Ordinal)) return 0;
        SceneAccess.Set(set, attribute, value);
        return 1;
    }

    private static string? Current(Scene scene, TransferValue v)
    {
        if (v.PropertySet == HiCadTarget.Scene) return SceneAccess.Get(scene.AttributeSet, v.Name);
        var target = v.PropertySet.StartsWith(HiCadTarget.Sheet + ":", StringComparison.Ordinal) ? v.PropertySet.Substring(HiCadTarget.Sheet.Length + 1) : null;
        var sheets = SceneAccess.Sheets(scene).Where(s => target is null || string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase)).ToList();
        var values = sheets.Select(s => SceneAccess.SheetValue(scene, s, v.Name)).Distinct().ToList();
        return values.Count == 1 ? values[0] : values.Count == 0 ? null : string.Join(" / ", values);
    }

    private static bool SafeModified(Scene scene)
    {
        try { return scene.Modified; } catch (Exception) { return false; }
    }

    /// <summary>Arbeitsbereich und Tresorpfad: Auftragsordner unter einem Arbeitsbereich (client.json bzw. PDM_WORKSPACES).</summary>
    private static bool Locate(SceneStatus status)
    {
        var path = status.Path!;
        foreach (var root in ClientSettings.WorkspaceRoots())
        {
            var full = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/');
            if (!path.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            // Auftragsordner kann eine Ebene tiefer liegen (Aufträge\2026\26001 - ...): erster Ordner mit fuenfstelliger Nummer
            var rest = path.Substring(full.Length + 1).Split('\\');
            var orderIndex = Array.FindIndex(rest, p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^\d{5}(\D|$)"));
            if (orderIndex < 0 || orderIndex >= rest.Length - 1) continue;
            status.WorkspaceRoot = System.IO.Path.Combine(new[] { full }.Concat(rest.Take(orderIndex)).ToArray());
            status.FolderPath = string.Join("/", rest.Skip(orderIndex).Take(rest.Length - orderIndex - 1));
            return true;
        }
        status.Problem = "Die Szene liegt nicht in einem Auftragsordner des Arbeitsbereichs (" +
                         string.Join("; ", ClientSettings.WorkspaceRoots()) + ").";
        return false;
    }
}
