using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>
/// Gestelltes Inventor fuer Ablaeufe auf dem Arbeitsplatz: Referenzen stehen als Zeilen „REF:Pfad“, iProperties als
/// „PROP:Name=Wert“ in der Textdatei. Liest (Check-in), biegt Referenzen um und schreibt Eigenschaften.
/// </summary>
internal sealed class TextInventor : IInventorFileSource, IReferenceReplacer, IPropertyFileWriter
{
    public static void SetReferences(string file, params string[] children) =>
        File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.StartsWith("REF:")).Concat(children.Select(c => "REF:" + c)));

    public static List<string> References(string file) =>
        File.ReadAllLines(file).Where(l => l.StartsWith("REF:")).Select(l => l[4..]).ToList();

    public static Dictionary<string, string> Properties(string file) =>
        File.ReadAllLines(file).Where(l => l.StartsWith("PROP:")).Select(l => l[5..].Split('=', 2)).ToDictionary(p => p[0], p => p[1]);

    public static void SetProperty(string file, string name, string value) =>
        File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.StartsWith("PROP:" + name + "=")).Append($"PROP:{name}={value}"));

    public InventorFileInfo Read(string path)
    {
        var kind = Path.GetExtension(path).ToLowerInvariant() switch { ".iam" => DocumentKind.Assembly, ".idw" => DocumentKind.Drawing, _ => DocumentKind.Part };
        return new InventorFileInfo(path, kind, Properties(path), References(path).Select(r => new InventorReference(r, !File.Exists(r))).ToList());
    }

    public int Replace(string file, IReadOnlyList<(string Old, string New)> map)
    {
        var refs = References(file);
        var n = 0;
        var result = refs.Select(r =>
        {
            var hit = map.FirstOrDefault(m => string.Equals(m.Old, r, StringComparison.OrdinalIgnoreCase));
            if (hit.Old is null) return r;
            n++;
            return hit.New;
        }).ToArray();
        SetReferences(file, result);
        return n;
    }

    public List<(string Path, string Set, string Name, string Value)> Written { get; } = new();

    public int Write(string path, IEnumerable<(string Set, string Name, string Value)> values)
    {
        var list = values.ToList();
        foreach (var (set, name, value) in list)
        {
            Written.Add((path, set, name, value));
            SetProperty(path, name, value);
        }
        return list.Count;
    }
}

/// <summary>Keine Vorschaubilder: Der Windows-Vorschau-Handler fuer .ipt/.iam auf Textdateien stoert parallele Tests.</summary>
internal sealed class NoPreviews : Pdm.Client.IPreviewProvider
{
    public static readonly NoPreviews Instance = new();

    public byte[]? TryCreatePng(string filePath) => null;
}
