# ERP-Anbindung (Wagner ERP)

## Richtung und Begründung

**Das PDM schiebt, das ERP empfängt.** Grund ist die Anmeldung: Das ERP
akzeptiert einen API-Schlüssel im Kopf `X-API-Key`, das PDM dagegen verlangt
Windows-Anmeldung (Negotiate). Ein .NET-Client kann den Schlüssel mühelos
mitschicken; umgekehrt müsste der Node-Dienst des ERP SPNEGO sprechen. Die
Richtung deckt sich außerdem mit dem Konzept (§2, Punkt 8): „Die Stückliste
kommt aus der CAD-Struktur, wird im PDM gepflegt und sauber ans ERP übergeben."

## Was heute geht

Ein **freigegebener Artikel** lässt sich ans ERP übergeben:

```
POST /api/articles/{id}/erp-export
```

Die Übergabe legt den Artikel im ERP an oder aktualisiert ihn, wenn es ihn
schon gibt. Mehrfaches Aufrufen ändert nichts am Ergebnis.

Automatisch bei der Freigabe passiert das **noch nicht** — siehe „Offen".

## Einrichtung

```json
"Pdm": {
  "Erp": {
    "Enabled": true,
    "BaseUrl": "http://localhost:3001/api/v1",
    "ApiKey": "weapi_…",
    "ArticleCategory": "PDM",
    "DefaultUnit": "Stk."
  }
}
```

Der Schlüssel gehört **nicht** in `appsettings.json`, sondern in die
Benutzergeheimnisse (`dotnet user-secrets`) oder eine Umgebungsvariable
(`Pdm__Erp__ApiKey`).

Erzeugt wird er im ERP unter **Einstellungen → Benutzer → API-Schlüssel**, für
ein Dienstkonto mit der Rolle „Mitarbeiter" und genau diesen Rechten:

| Modul im ERP | Stufe |
| --- | --- |
| Artikel | Bearbeiten |
| Stücklisten | Bearbeiten |
| Projekte | Lesen |
| alles andere | Kein Zugriff |

Antwortet das ERP mit **401**, ist der Schlüssel falsch oder widerrufen; bei
**403** fehlt dem Dienstkonto ein Modulrecht.

## Abbildung Artikel → ERP

| PDM | ERP (`sales-articles`) | Anmerkung |
| --- | --- | --- |
| `Number` (A000042) | `articleNumber` | **Das PDM führt die Nummer.** |
| `Name` | `name` | |
| `StandardDesignation` → `Material` → `Name` | `description` | Das ERP verlangt eine Beschreibung. |
| — | `unitPrice` | Beim Anlegen 0, beim Aktualisieren **nicht angefasst**. |
| — | `category` | Fest `PDM`, trennt Konstruktions- von Verkaufsartikeln. |
| — | `unit` | Fest `Stk.` |

Zwei Entscheidungen stecken darin:

1. **Nur freigegebene Artikel.** Was in Arbeit ist, hat im ERP nichts zu suchen.
2. **Der Preis bleibt dem ERP.** Das PDM kennt keine Verkaufspreise; ein
   gepflegter Preis darf nicht mit 0 überschrieben werden. Deshalb enthält die
   Aktualisierung kein `unitPrice`.

## Nachweis

`tests/Pdm.Server.Tests/ErpExportTests.cs` (7 Tests, gestellter HTTP-Handler):
anlegen, aktualisieren ohne Preis, zweimal übergeben legt nichts doppelt an,
nicht freigegebene Artikel werden abgewiesen, ohne Einschalten passiert nichts,
403 und fehlender Schlüssel werden verständlich gemeldet.

Zusätzlich gegen ein **echtes ERP** geprüft (Testdatenbank, 15.11.2026):

```
POST /sales-articles  → 201
Wiederfinden über die Liste → gefunden
PUT ohne unitPrice    → 200, Preis danach: 42.5   (vorher gesetzt, bleibt erhalten)
```

## Offen

- **Automatisch bei der Freigabe.** Dafür braucht es einen Ausgangskorb
  (Outbox) im PDM: Die Freigabe darf nicht scheitern, nur weil das ERP gerade
  nicht erreichbar ist. Die vorhandene Job-Tabelle passt nicht, sie ist fest
  auf Ableitungen zugeschnitten (`DocumentId`, `VersionNumber`,
  `DerivativeFormat`).
- **Stücklisten.** `GET /documents/{id}/bom` liefert sie bereits; die
  Gegenstelle im ERP (`/bom`) erwartet Fertigteile als Bezugspunkt. Die
  Zuordnung PDM-Artikel ↔ ERP-Fertigteil ist noch nicht entschieden.
- **Projektzuordnung.** Ob die PDM-`ProjectNumber` dasselbe Format hat wie die
  ERP-Projektnummer (26004), ist offen. Solange das nicht geklärt ist, wird
  kein Projekt mitgegeben.
- **Suche über die Nummer.** Das ERP hat keinen Filter dafür, der Client holt
  die ganze Artikelliste und vergleicht selbst. Bei einigen hundert Artikeln
  unkritisch, aber kein Dauerzustand.
- **Kein Transportschutz.** Der Schlüssel geht im Klartext über HTTP. Auf
  demselben Rechner unkritisch, über das Netz gehört HTTPS davor.
