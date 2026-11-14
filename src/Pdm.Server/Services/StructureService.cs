using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Modell- und Produktstruktur (Erweiterung E9, Erweiterungsplan §8.4). Die Struktur kommt beim Einchecken aus dem CAD
/// und haengt an der Baugruppenversion. Kinder sind Dokumente (mit ihrem Artikel) oder Bibliotheksartikel
/// (Normteile/Kaufteile ohne Dokument, Entscheidung 10). Daraus entstehen der Strukturbaum und die Stuecklisten.
/// </summary>
public sealed partial class StructureService(PdmDbContext db, ArticleService articles)
{
    /// <summary>Tiefe, ab der der Baum abgeschnitten wird (Schutz gegen Zyklen in fehlerhaften Daten).</summary>
    public const int MaxDepth = 30;

    /// <summary>Positionen einer Baugruppenversion anlegen (in der Check-in-Transaktion, ohne Speichern).</summary>
    public async Task AddAsync(Document parent, Guid versionId, IReadOnlyList<StructureEntry> entries, Func<string, Document> childDocument, string user,
        CancellationToken ct)
    {
        var sort = 0;
        foreach (var e in entries)
        {
            var item = new StructureItem
            {
                Id = Guid.NewGuid(),
                ParentVersionId = versionId,
                Sort = ++sort,
                Occurrences = e.Occurrences,
                BomStructure = e.BomStructure,
                ItemNumber = Trim(e.ItemNumber, 32),
                Quantity = e.Quantity,
                TotalQuantity = Trim(e.TotalQuantity is null ? null : Scale(e.TotalQuantity, 1, 1) ?? e.TotalQuantity, 64),   // "234.000 mm" -> "234 mm"
                Within = Trim(e.Within, 32),
            };
            if (e.Child is not null) item.ChildDocumentId = childDocument(e.Child).Id;
            else if (e.Part is not null) item.ChildArticleId = (await articles.ScenePartArticleAsync(parent, e.Part, user, ct)).Id;
            else item.ChildArticleId = (await articles.LibraryArticleAsync(e.Library!, user, ct)).Id;
            db.StructureItems.Add(item);
        }
    }

    private static string? Trim(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length > max ? t[..max] : t;
    }

    // ------------------------------------------------------------------ Strukturbaum

    /// <summary>Modellstruktur einer Baugruppe: angegebene (sonst neueste) Version, Kinder jeweils mit ihrer neuesten Version.</summary>
    public async Task<IReadOnlyList<StructureNode>> TreeAsync(Guid documentId, int? version, CancellationToken ct)
    {
        var (_, rootVersion) = await RootAsync(documentId, version, ct);
        var graph = await LoadAsync(rootVersion.Id, ct);
        return Build(graph, rootVersion.Id, [documentId], 0);
    }

    private IReadOnlyList<StructureNode> Build(Graph g, Guid versionId, HashSet<Guid> path, int depth)
    {
        if (depth >= MaxDepth || !g.Items.TryGetValue(versionId, out var items)) return [];
        var levels = new SceneLevels(items);
        return BuildLevel(g, levels.Top, levels, path, depth, []);
    }

    private List<StructureNode> BuildLevel(Graph g, IReadOnlyList<StructureItem> items, SceneLevels levels, HashSet<Guid> path, int depth, HashSet<string> scenePath)
    {
        var result = new List<StructureNode>(items.Count);
        foreach (var i in items)
        {
            IReadOnlyList<StructureNode> children = [];
            if (i.ChildDocument is { } child && g.LatestVersion.TryGetValue(child.Id, out var childVersion) && path.Add(child.Id))
            {
                children = Build(g, childVersion, path, depth + 1);
                path.Remove(child.Id);
            }
            else if (levels.Children(i) is { Count: > 0 } inner && depth + 1 < MaxDepth && scenePath.Add(i.ItemNumber!))
            {
                children = BuildLevel(g, inner, levels, path, depth + 1, scenePath);
                scenePath.Remove(i.ItemNumber!);
            }
            result.Add(new StructureNode(i.ItemNumber, i.Occurrences, i.Quantity ?? i.Occurrences, i.TotalQuantity, i.BomStructure,
                i.ChildDocument is null ? null : ArticleService.ToDocumentSummary(i.ChildDocument),
                ArticleOf(i) is { } a ? ArticleService.ToSummary(a, i.ChildDocument is { } d && a.MainDocumentId == d.Id ? d : null) : null,
                children));
        }
        return result;
    }

    private static Article? ArticleOf(StructureItem i) => i.ChildArticle ?? i.ChildDocument?.Article;

    private async Task<(Document Doc, DocumentVersion Version)> RootAsync(Guid documentId, int? version, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article)
                      .FirstOrDefaultAsync(d => d.Id == documentId, ct)
                  ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var number = version ?? doc.LatestVersion;
        var v = await db.DocumentVersions.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId && x.VersionNumber == number, ct)
                ?? throw PdmException.NotFound($"Version {number} nicht gefunden.");
        return (doc, v);
    }

    /// <summary>
    /// Ebenen innerhalb EINER Version (HiCAD-Szene, E7g): Positionen mit <see cref="StructureItem.Within"/> haengen unter
    /// dem Szenenteil mit dieser Position. Ohne <c>Within</c> (Inventor, aeltere Szenen) ist alles oberste Ebene. Verweist
    /// <c>Within</c> auf eine Position, die es nicht als Szenenteil gibt, bleibt die Position oben (nichts geht verloren).
    /// </summary>
    private sealed class SceneLevels
    {
        private readonly Dictionary<string, List<StructureItem>> _inner = new(StringComparer.Ordinal);

        public SceneLevels(List<StructureItem> items)
        {
            if (!items.Any(i => i.Within is not null))
            {
                Top = items;
                return;
            }
            var parents = items.Where(IsScenePart).Select(i => i.ItemNumber!).ToHashSet(StringComparer.Ordinal);
            var top = new List<StructureItem>();
            foreach (var i in items)
            {
                if (i.Within is { } w && parents.Contains(w) && w != i.ItemNumber)
                {
                    if (!_inner.TryGetValue(w, out var list)) _inner[w] = list = [];
                    list.Add(i);
                }
                else top.Add(i);
            }
            Top = top;
        }

        public IReadOnlyList<StructureItem> Top { get; }

        public IReadOnlyList<StructureItem> Children(StructureItem i) =>
            IsScenePart(i) && _inner.TryGetValue(i.ItemNumber!, out var list) ? list : [];

        private static bool IsScenePart(StructureItem i) => i.ItemNumber is not null && i.ChildArticle?.ScenePosition is not null;
    }

    private sealed record Graph(Dictionary<Guid, List<StructureItem>> Items, Dictionary<Guid, Guid> LatestVersion);

    /// <summary>Alle Positionen ab der Wurzelversion, Ebene fuer Ebene (Kinder jeweils in ihrer neuesten Version).</summary>
    private async Task<Graph> LoadAsync(Guid rootVersionId, CancellationToken ct)
    {
        var items = new Dictionary<Guid, List<StructureItem>>();
        var latest = new Dictionary<Guid, Guid>();
        var pending = new List<Guid> { rootVersionId };
        for (var level = 0; pending.Count > 0 && level < MaxDepth; level++)
        {
            var batch = pending;
            var loaded = await db.StructureItems.AsNoTracking()
                .Include(s => s.ChildDocument!).ThenInclude(d => d.Project)
                .Include(s => s.ChildDocument!).ThenInclude(d => d.Article!).ThenInclude(a => a.Project)
                .Include(s => s.ChildArticle!).ThenInclude(a => a.Project)
                .Where(s => batch.Contains(s.ParentVersionId))
                .ToListAsync(ct);
            foreach (var group in loaded.GroupBy(s => s.ParentVersionId)) items[group.Key] = group.OrderBy(s => s.Sort).ToList();

            var childDocs = loaded.Where(s => s.ChildDocument is not null && !latest.ContainsKey(s.ChildDocumentId!.Value))
                .Select(s => s.ChildDocument!).GroupBy(d => d.Id).Select(g => g.First()).ToList();
            if (childDocs.Count == 0) break;
            var ids = childDocs.Select(d => d.Id).ToList();
            var versions = await db.DocumentVersions.AsNoTracking()
                .Where(v => ids.Contains(v.DocumentId))
                .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v.Id, v.DocumentId, v.VersionNumber, d.LatestVersion })
                .Where(x => x.VersionNumber == x.LatestVersion)
                .ToListAsync(ct);
            pending = [];
            foreach (var v in versions)
            {
                latest[v.DocumentId] = v.Id;
                if (!items.ContainsKey(v.Id)) pending.Add(v.Id);
            }
        }
        return new Graph(items, latest);
    }

    // ------------------------------------------------------------------ Stueckliste

    /// <summary>
    /// Stueckliste der neuesten Version. Strukturiert: erste Ebene wie im CAD (Pos.-Nr. und Menge aus der CAD-Stueckliste,
    /// sonst aus den Vorkommen; Phantom aufgeloest, Referenz weggelassen). Teileliste: alle Ebenen, Mengen multipliziert,
    /// Baugruppen aufgeloest (ausser Kauf- und untrennbaren Baugruppen).
    /// </summary>
    public async Task<BomInfo> BomAsync(Guid documentId, BomMode mode, CancellationToken ct)
    {
        var (doc, version) = await RootAsync(documentId, null, ct);
        var graph = await LoadAsync(version.Id, ct);
        var rows = mode == BomMode.Structured ? Structured(graph, version.Id) : PartsOnly(graph, version.Id);
        return new BomInfo(ArticleService.ToDocumentSummary(doc), version.VersionNumber, mode, rows);
    }

    private List<BomRow> Structured(Graph g, Guid versionId)
    {
        var items = g.Items.GetValueOrDefault(versionId) ?? [];
        if (items.Any(i => i.Within is not null))
        {
            // HiCAD-Szene mit Baugruppen (E7g): Ebenen wie im CAD, Menge je uebergeordnete Baugruppe
            var levels = new SceneLevels(items);
            var rows = new List<BomRow>(items.Count);
            void Add(IReadOnlyList<StructureItem> level, int depth, HashSet<string> path)
            {
                foreach (var i in level.Where(i => i.ItemNumber is not null && Relevant(i.BomStructure))
                             .OrderBy(i => NaturalKey(i.ItemNumber!), StringComparer.Ordinal))
                {
                    rows.Add(Row(i.ItemNumber!, i.Quantity ?? i.Occurrences, i.TotalQuantity, i) with { Level = depth });
                    if (levels.Children(i) is { Count: > 0 } inner && depth + 1 < MaxDepth && path.Add(i.ItemNumber!))
                    {
                        Add(inner, depth + 1, path);
                        path.Remove(i.ItemNumber!);
                    }
                }
            }
            Add(levels.Top, 0, []);
            return rows;
        }
        if (items.Any(i => i.ItemNumber is not null))
        {
            // Strukturierte CAD-Stueckliste vorhanden: Inventor hat Phantom-Kinder schon hochgezogen
            return items.Where(i => i.ItemNumber is not null && Relevant(i.BomStructure))
                .OrderBy(i => NaturalKey(i.ItemNumber!), StringComparer.Ordinal)
                .Select(i => Row(i.ItemNumber!, i.Quantity ?? i.Occurrences, i.TotalQuantity, i))
                .ToList();
        }
        // Ohne CAD-Stueckliste: aus den Vorkommen, Phantom-Baugruppen aufloesen
        var acc = new Accumulator();
        Walk(g, versionId, 1, 0, acc, expandAssemblies: false);
        return acc.Rows();
    }

    private List<BomRow> PartsOnly(Graph g, Guid versionId)
    {
        var acc = new Accumulator();
        Walk(g, versionId, 1, 0, acc, expandAssemblies: true);
        return acc.Rows(sortByArticle: true);
    }

    private void Walk(Graph g, Guid versionId, decimal factor, int depth, Accumulator acc, bool expandAssemblies)
    {
        if (depth >= MaxDepth || !g.Items.TryGetValue(versionId, out var items)) return;
        var levels = new SceneLevels(items);
        WalkLevel(g, levels.Top, levels, factor, depth, acc, expandAssemblies, []);
    }

    private void WalkLevel(Graph g, IReadOnlyList<StructureItem> level, SceneLevels levels, decimal factor, int depth, Accumulator acc,
        bool expandAssemblies, HashSet<string> scenePath)
    {
        foreach (var i in level.Where(i => i.Occurrences > 0 && i.BomStructure != BomStructure.Reference))
        {
            var quantity = factor * i.Occurrences;
            // Baugruppe innerhalb einer HiCAD-Szene (E7g): in der Teileliste aufloesen wie eine Unterbaugruppe
            if (expandAssemblies && i.BomStructure is not (BomStructure.Purchased or BomStructure.Inseparable)
                && levels.Children(i) is { Count: > 0 } inner && depth + 1 < MaxDepth && scenePath.Add(i.ItemNumber!))
            {
                WalkLevel(g, inner, levels, quantity, depth + 1, acc, expandAssemblies, scenePath);
                scenePath.Remove(i.ItemNumber!);
                continue;
            }
            var hasChildren = i.ChildDocument is { } d && g.LatestVersion.TryGetValue(d.Id, out var cv) && g.Items.ContainsKey(cv);
            var expand = hasChildren && (i.BomStructure == BomStructure.Phantom
                                         || expandAssemblies && i.BomStructure is not (BomStructure.Purchased or BomStructure.Inseparable));
            if (expand) Walk(g, g.LatestVersion[i.ChildDocument!.Id], quantity, depth + 1, acc, expandAssemblies);
            else if (i.BomStructure != BomStructure.Phantom) acc.Add(i, quantity, Scale(i.TotalQuantity, i.Occurrences, quantity));
        }
    }

    private static bool Relevant(BomStructure s) => s is not (BomStructure.Reference or BomStructure.Phantom);

    private static BomRow Row(string position, decimal quantity, string? total, StructureItem i)
    {
        var a = ArticleOf(i);
        var d = i.ChildDocument;
        return new BomRow(position, quantity, total, a?.Number, a?.Kind,
            a?.Name ?? (d is null ? "?" : Path.GetFileNameWithoutExtension(d.FileName)),
            a?.PartNumber, a?.StandardDesignation, d?.Number, d?.FileName,
            a?.LibraryKey is not null ? a.State : d?.State ?? a?.State,
            a?.LibraryKey is not null ? a.Revision : d?.Revision ?? a?.Revision,
            i.BomStructure, a?.Material);
    }

    /// <summary>Gesamtmenge mit Einheit ("234.000 mm" bei 2 Stueck) auf eine andere Stueckzahl umrechnen.</summary>
    public static string? Scale(string? total, int occurrences, decimal quantity)
    {
        if (total is null || occurrences <= 0) return null;
        var m = TotalPattern().Match(total.Trim());
        if (!m.Success) return quantity == occurrences ? total : null;
        if (!decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value)) return null;
        var scaled = value / occurrences * quantity;
        return $"{scaled.ToString("0.###", CultureInfo.InvariantCulture)} {m.Groups[2].Value}";
    }

    [GeneratedRegex(@"^([0-9]+(?:[.,][0-9]+)?)\s*([^\d\s].*)$")]
    private static partial Regex TotalPattern();

    /// <summary>Pos.-Nr. natuerlich sortieren ("2" vor "10", "1.2" vor "1.10").</summary>
    public static string NaturalKey(string itemNumber) =>
        Regex.Replace(itemNumber, @"\d+", m => m.Value.PadLeft(8, '0'));

    /// <summary>Fasst gleiche Artikel bzw. Dokumente zusammen und vergibt Positionen 1, 2, ...</summary>
    private sealed class Accumulator
    {
        private readonly List<(string Key, StructureItem Item, decimal Quantity, decimal? Total, string? Unit, bool TotalValid)> _rows = [];

        public void Add(StructureItem i, decimal quantity, string? total)
        {
            var key = ArticleOf(i) is { } a ? "A:" + a.Id : i.ChildDocumentId is { } d ? "D:" + d : "I:" + i.Id;
            var (value, unit) = Split(total);
            var index = _rows.FindIndex(r => r.Key == key);
            if (index < 0)
            {
                _rows.Add((key, i, quantity, value, unit, total is null || value is not null));
                return;
            }
            var r = _rows[index];
            var valid = r.TotalValid && (r.Unit == unit) && (r.Total is null) == (value is null);
            _rows[index] = (key, r.Item, r.Quantity + quantity, valid && r.Total is not null ? r.Total + value : null, r.Unit, valid);
        }

        public List<BomRow> Rows(bool sortByArticle = false)
        {
            var ordered = sortByArticle
                ? _rows.OrderBy(r => ArticleOf(r.Item)?.Number ?? "~" + r.Item.ChildDocument?.FileName, StringComparer.Ordinal).ToList()
                : _rows;
            return ordered.Select((r, n) => Row((n + 1).ToString(CultureInfo.InvariantCulture), r.Quantity,
                r.TotalValid && r.Total is not null ? $"{r.Total.Value.ToString("0.###", CultureInfo.InvariantCulture)} {r.Unit}" : null, r.Item)).ToList();
        }

        private static (decimal? Value, string? Unit) Split(string? total)
        {
            if (total is null) return (null, null);
            var m = TotalPattern().Match(total.Trim());
            return m.Success && decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
                ? (v, m.Groups[2].Value)
                : (null, null);
        }
    }
}
