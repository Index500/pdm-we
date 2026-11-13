using Pdm.Contracts;

namespace Pdm.Server.Services;

/// <summary>Deutsche Bezeichnungen für Meldungen an die Anwender.</summary>
public static class Texts
{
    public static string State(LifecycleState state) => state switch
    {
        LifecycleState.InWork => "in Arbeit",
        LifecycleState.InReview => "in Prüfung",
        LifecycleState.Released => "freigegeben",
        LifecycleState.Obsolete => "ungültig",
        _ => state.ToString(),
    };

    public static string Kind(DocumentKind kind) => kind switch
    {
        DocumentKind.Part => "Bauteil",
        DocumentKind.Assembly => "Baugruppe",
        DocumentKind.Drawing => "Zeichnung",
        DocumentKind.Scene => "Szene",
        DocumentKind.Derived => "Ableitung",
        _ => "sonstiges Dokument",
    };

    public static string Relation(RelationType type) => RelationTypes.Text(type);

    /// <summary>"Konstrukteur, Prüfer" (bzw. mit anderem Trenner, z. B. " oder ").</summary>
    public static string Roles(PdmRole roles, string separator = ", ")
    {
        var names = new List<string>();
        if ((roles & PdmRole.Designer) != 0) names.Add("Konstrukteur");
        if ((roles & PdmRole.Reviewer) != 0) names.Add("Prüfer");
        if ((roles & PdmRole.Admin) != 0) names.Add("Admin");
        return names.Count == 0 ? "keine" : string.Join(separator, names);
    }

    public static string Action(LifecycleAction action) => action switch
    {
        LifecycleAction.Submit => "Zur Prüfung",
        LifecycleAction.Reject => "Zurückweisen",
        LifecycleAction.Release => "Freigeben",
        LifecycleAction.Revise => "Neuer Index",
        LifecycleAction.Obsolete => "Ungültig setzen",
        _ => action.ToString(),
    };
}
