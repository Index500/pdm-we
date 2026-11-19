# ERP-Anbindung (Wagner ERP)

## Richtung und Begründung

**Das PDM schiebt, das ERP empfängt.** Grund ist die Anmeldung: Das ERP
akzeptiert einen API-Schlüssel im Kopf `X-API-Key`, das PDM dagegen verlangt
Windows-Anmeldung (Negotiate). Ein .NET-Client kann den Schlüssel mühelos
mitschicken; umgekehrt müsste der Node-Dienst des ERP SPNEGO sprechen. Die
Richtung deckt sich außerdem mit dem Konzept (§2, Punkt 8): „Die Stückliste
kommt aus der CAD-Struktur, wird im PDM gepflegt und sauber ans ERP übergeben."

## Was heute geht

Die Freigabe eines Artikels merkt ihn im **Ausgangskorb** vor; ein
Hintergrunddienst schickt ihn ans ERP. Zusätzlich lässt sich ein Artikel von
Hand übergeben:

Im Explorer zeigt die Schaltfläche **ERP-Übergabe** den Ausgangskorb: was
wartet, was übergeben ist und was aufgegeben wurde, mit der letzten Meldung
des ERP. Die Ansicht aktualisiert sich alle fünf Sekunden von selbst;
aufgegebene Einträge lassen sich dort erneut einreihen.

Über die API:

| Zweck | Aufruf |
| --- | --- |
| Sofort übergeben | `POST /api/articles/{id}/erp-export` |
| Ausgangskorb ansehen | `GET /api/erp/outbox` (mit `?includeDone=true` auch Erledigtes) |
| Aufgegebenen Eintrag wiederholen | `POST /api/erp/outbox/{id}/retry` |

Die Übergabe legt den Artikel im ERP an oder aktualisiert ihn, wenn es ihn
schon gibt. Mehrfaches Aufrufen ändert nichts am Ergebnis.

### Warum ein Ausgangskorb

Die Freigabe schreibt nur einen Zettel — in derselben Transaktion wie die
Freigabe selbst, genau wie bei den Ableitungen. Gesendet wird danach. Damit
scheitert **keine Freigabe daran, dass das ERP gerade aus ist**, und ein
misslungener Versuch geht nicht verloren.

Der Sender läuft alle 30 Sekunden. Nach einem Fehlschlag wächst die Wartezeit
(1, 2, 4, 8 … Minuten, höchstens eine Stunde); nach acht vergeblichen
Versuchen bleibt der Eintrag als „Failed" liegen und wartet auf einen Blick.
Ein zweites Freigeben legt keinen zweiten offenen Eintrag an.

Die vorhandene Job-Tabelle war dafür nicht brauchbar: Sie ist fest auf
Ableitungen zugeschnitten (Dokument, Version, Format) und wird vom
Worker-Prozess abgeholt, der eine CAD-Installation braucht. Die ERP-Übergabe
ist nur ein HTTP-Aufruf.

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

Der Schlüssel gehört **nicht** in eine versionierte `appsettings.json`.
Für die Entwicklung sind Benutzergeheimnisse (`dotnet user-secrets`) möglich.
Beim installierten Windows-Dienst liegt er in der zugriffsgeschützten
`C:\ProgramData\PDM W+E\server.json` (Administratoren, SYSTEM und Dienstkonto).
Alternativ kann eine passend geschützte Dienstumgebung verwendet werden
(`Pdm__Erp__ApiKey`). Schlüssel nie in Protokollen oder im Repository ablegen.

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

`tests/Pdm.Server.Tests/ErpOutboxTests.cs` (7 Tests): Freigabe merkt vor, ohne
eingeschaltete Anbindung passiert nichts, zweimal freigeben legt nur einen
offenen Eintrag an, Erfolg schließt ab, ein ausgefallenes ERP verschiebt den
nächsten Versuch, nach acht Versuchen wird aufgegeben und lässt sich
wiederholen.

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

## Praxistest der installierten Verbindung (15.11.2026)

- Installierter PDM-Server 0.34.0, PostgreSQL, ERP auf demselben Rechner
  (`http://localhost:3001/api/v1`). Dienstkonto „PDM W+E“: Artikel und
  Stücklisten bearbeiten, Projekte lesen; übrige Module ohne Zugriff.
- Schlüssel mit einer lesenden ERP-Abfrage geprüft, Verbindung aktiviert,
  PDM-Dienst neu gestartet. Serverprotokoll bestätigt den gestarteten
  ERP-Ausgangskorb (30-Sekunden-Takt).
- Freigegebenen Artikel **A000002 „Fassade Links“**, Index 001, aus
  **26099 – PDM Probelauf** über den PDM-Endpunkt `erp-export` übertragen.
  Erste Antwort: `created: true`. Im ERP sichtbar mit Nummer und Benennung,
  Kategorie `PDM`, Einheit `Stk.`, Anfangspreis 0,00 Euro.
- Zweite Übergabe: `created: false`, identische ERP-Artikel-ID; Aktualisierung
  mit HTTP 200 bestätigt. Kein zweiter Artikel angelegt.
- Die manuelle Direktübergabe erzeugt keinen Ausgangskorb-Eintrag.
  Der Ausgangskorb war vor dem Test leer. Eine automatische Übertragung
  nach einer neuen Freigabe ist damit noch nicht im Echtbetrieb nachgewiesen.
  Stücklisten und Projektzuordnung wurden nicht übertragen.

## Offen

- **Die Explorer-Ansicht ist nicht im laufenden Programm geprüft.** Sie folgt
  der Auftragsübersicht Zeile für Zeile, gebaut und übersetzt wird sie
  fehlerfrei — angesehen hat sie noch niemand.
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
