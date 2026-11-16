using System.Collections.Concurrent;
using Pdm.Contracts;

namespace Pdm.Server.Services;

/// <summary>
/// Welche Worker fragen Auftraege ab und wann zuletzt (fuer die Jobuebersicht: "laeuft der Worker?").
/// Nur im Speicher: Worker fragen alle 10-15 Sekunden, nach einem Serverneustart sind sie sofort wieder da.
/// </summary>
public sealed class WorkerRegistry
{
    private readonly ConcurrentDictionary<string, WorkerInfo> _workers = new(StringComparer.OrdinalIgnoreCase);

    public void Seen(string name, string user, IReadOnlyList<DerivativeFormat> formats, IReadOnlyList<CadSystem> cadSystems, DateTime nowUtc) =>
        _workers[name] = new WorkerInfo(name, user, formats, cadSystems, nowUtc, null);

    public IReadOnlyList<WorkerInfo> All() => _workers.Values.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
}
