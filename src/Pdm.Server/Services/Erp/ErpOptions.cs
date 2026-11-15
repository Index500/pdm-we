namespace Pdm.Server.Services.Erp;

/// <summary>
/// Anbindung an das Wagner-ERP (Konfiguration unter <c>Pdm:Erp</c>).
///
/// Die Uebergabe laeuft bewusst in eine Richtung: Das PDM schiebt, das ERP
/// empfaengt. Grund ist die Anmeldung — das ERP akzeptiert einen API-Schluessel
/// im Kopf <c>X-API-Key</c>, waehrend das PDM Windows-Anmeldung verlangt, die
/// ein Node-Dienst nur muehsam sprechen koennte.
/// </summary>
public sealed class ErpOptions
{
    /// <summary>Ohne dies passiert gar nichts — Standard ist aus.</summary>
    public bool Enabled { get; set; }

    /// <summary>Basisadresse der ERP-API, z. B. <c>http://localhost:3001/api/v1</c>.</summary>
    public string BaseUrl { get; set; } = "http://localhost:3001/api/v1";

    /// <summary>
    /// Schluessel des ERP-Dienstkontos (dort unter Einstellungen → Benutzer erzeugt).
    /// Gehoert in die Benutzergeheimnisse oder eine Umgebungsvariable, nicht in appsettings.json.
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// Kategorie, unter der Konstruktionsartikel im ERP erscheinen. Trennt sie von
    /// den dort gepflegten Verkaufsartikeln.
    /// </summary>
    public string ArticleCategory { get; set; } = "PDM";

    /// <summary>Mengeneinheit, die das ERP fuer uebergebene Artikel bekommt.</summary>
    public string DefaultUnit { get; set; } = "Stk.";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
