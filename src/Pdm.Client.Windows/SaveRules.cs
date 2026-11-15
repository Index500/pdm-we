using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>
/// Darf eine Datei, die im PDM ist, im CAD gespeichert werden, ohne dass die Arbeit verloren geht? Freigegebenes und
/// In-Pruefung ist schreibgeschuetzt (kein Check-in moeglich), von anderen Ausgechecktes ebenso. Dann warnt das Add-in
/// vor dem Speichern - verhindert wird nichts, die Datei gehoert dem Anwender.
/// </summary>
public static class SaveRules
{
    /// <returns>Warnung fuer den Anwender oder null, wenn Speichern unbedenklich ist.</returns>
    public static string? Warning(WorkspaceEntry entry, string? currentUser)
    {
        var name = $"{entry.Number} {entry.FileName}";
        return entry.State switch
        {
            LifecycleState.Released => $"{name} ist freigegeben. Änderungen lassen sich nicht einchecken – zuerst im PDM „Neuer Index“.",
            LifecycleState.InReview => $"{name} ist in Prüfung. Änderungen lassen sich erst nach dem Zurückweisen einchecken.",
            LifecycleState.Obsolete => $"{name} ist ungültig. Änderungen lassen sich nicht einchecken.",
            _ when entry.LockedBy is { } by && !string.Equals(by, currentUser, StringComparison.OrdinalIgnoreCase) =>
                $"{name} ist von {by} ausgecheckt. Deine Änderungen lassen sich nicht einchecken, solange die Sperre besteht.",
            _ => null,
        };
    }
}
