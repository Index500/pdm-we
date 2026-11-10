# PDM W+E

Eigenes Produktdatenmanagement (PDM) für HiCAD und Autodesk Inventor. Funktionsumfang orientiert an ISD HELiOS.

## Inhalt

| Pfad | Inhalt |
|---|---|
| [PDM-Konzept.md](PDM-Konzept.md) | Konzept & Entwicklungsplan: Qualitätskriterien, Architektur, Datenmodell, CAD-Integration, Roadmap, Risiken |
| [docs/Entwicklungsumgebung.md](docs/Entwicklungsumgebung.md) | Werkzeuge, Einrichtung, Multi-Targeting HiCAD/Inventor, Datenbank |
| [docs/Plan-Erweiterung-…](docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md) | Plan: Zeichnungen, PDF/DWG/STEP mit Umlauf-Vermerk, Vorschau, Eigenschaften/Parameter, Projekte, Abgleich mit HELiOS, Installation als Windows-Programm (Setup-`.exe`) |
| `PdmWE.slnx` | Solution des Produkts (Phase 1) |
| `src/Pdm.Contracts` | Datenverträge Server ↔ Clients (`netstandard2.0`) |
| `src/Pdm.Server` | PDM-Server: ASP.NET Core (.NET 10), EF Core (PostgreSQL / SQLite), Dateitresor, Windows-Anmeldung |
| `src/Pdm.Client.Core` | Client-Bibliothek für Add-ins und Explorer (`net48` für HiCAD, `net8.0` für Inventor) |
| `src/Pdm.Client.Windows` | Windows-Bausteine: Vorschaubilder (Windows-Shell), Inventor-Dateien über Apprentice, Einchecken aus dem Arbeitsordner |
| `src/Pdm.Explorer` | PDM-Explorer (WPF): Projekte, Suche mit Miniaturen, Vorschau, PDM-Felder, Versionen, Referenzen, Verwendungsnachweis, Zeichnungen, Blätter, Protokoll, Einchecken, Aus-/Einchecken, Freigabe |
| `tests/Pdm.Client.Windows.Tests` | Tests der Windows-Bausteine (Vorschau, Arbeitsbereich, Check-in-Vorbereitung) |
| `tests/Pdm.Server.Tests` | End-to-End-Tests: echte Client-Bibliothek gegen echten Server |
| [src/HiCad.PdmSpike](src/HiCad.PdmSpike/README.md) | Technischer Spike HiCAD 2026 inkl. Prüfprotokoll |
| [src/Inventor.PdmSpike](src/Inventor.PdmSpike/README.md) | Technischer Spike Inventor 2025 inkl. Prüfprotokoll |

## Stand (10.11.2026)

- Konzept v0.3, beide CAD-Anbindungen technisch nachgewiesen
- **Phase 1 (Kern & Tresor) begonnen:** Server mit Datenmodell, inhaltsadressiertem Tresor, transaktionalem Check-in, Versionen, Referenzen „wie gespeichert“, Verwendungsnachweis, Sperren, Nummernkreisen und Protokoll. Rauchtest mit Windows-Anmeldung und echten Inventor-Dateien bestanden.
- **Freigabe- und Änderungswesen:** In Arbeit → In Prüfung → Freigegeben (Index 001, 002, …; Buchstaben einstellbar über `Pdm:Lifecycle:RevisionScheme`) → Neuer Index / Ungültig. Freigegebenes ist schreibgeschützt (kein Check-in, kein Auschecken). Baugruppen nur mit freigegebenen Teilen in der referenzierten Version. Vier-Augen-Prinzip optional (`Pdm:Lifecycle:FourEyes`).
- **Explorer** als erste Oberfläche, am laufenden Server mit echten Inventor-Dateien bedient.
- **Projekte + Feld-Mapping (E1) und Vorschau (E2)** aus dem [Erweiterungsplan](docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md): Projektnummer, Kunde, Bezeichnung einmal eingeben, Dokumente werden über den Auftragsordner zugeordnet, Felder zeigen Abgleich mit der Datei; Miniaturen und Vorschau; „Einchecken …“ mit automatischen Inventor-Referenzen.
- **Zeichnungen (E3):** Modellbezug der Inventor-Zeichnung (aktuell / veraltet), Freigabe eines Modells nur zusammen mit seiner Zeichnung (abschaltbar über `Pdm:Lifecycle:RequireDrawingsWithModel`), Blätter je Version (Format, Lage, Maßstab, Ansichten). Explorer-Reiter „Zeichnungen“/„Modelle“ und „Blätter“. Praxistest mit Auftrag 25031 bestanden.
- **69 Tests grün** (52 Server-E2E, 17 Windows-Client), Build ohne Warnungen.

## Bauen, testen, starten

```powershell
dotnet build PdmWE.slnx
dotnet test PdmWE.slnx
dotnet run --project src/Pdm.Server --launch-profile http
```

Explorer starten (Server muss laufen): `dotnet run --project src/Pdm.Explorer`. Andere Serveradresse: `--server=http://…` oder Umgebungsvariable `PDM_SERVER`.

Der Server läuft dann unter `http://localhost:5189`. Im Entwicklungsmodus nutzt er SQLite und einen Tresor unter
`%LOCALAPPDATA%\PdmWE\dev`, also ohne Datenbankserver. Für PostgreSQL siehe [docs/Entwicklungsumgebung.md](docs/Entwicklungsumgebung.md).

Die Spikes werden separat mit dem Compiler des .NET Frameworks gebaut (`build.ps1`, `build-watcher.ps1`).

## API (Auszug)

| Methode | Pfad | Zweck |
|---|---|---|
| `POST` | `/api/blobs/missing` | Welche Inhalte fehlen im Tresor? |
| `PUT` | `/api/blobs/{sha256}` | Inhalt hochladen (Hash wird geprüft, Deduplizierung) |
| `GET` | `/api/blobs/{sha256}` | Inhalt herunterladen |
| `POST` | `/api/checkin` | Transaktionaler Check-in mehrerer Dateien inkl. Referenzen |
| `GET` | `/api/documents?q=&folder=` | Suche |
| `GET` | `/api/documents/{id}` | Dokument mit allen Versionen und Referenzen |
| `GET` | `/api/documents/{id}/where-used` | Verwendungsnachweis |
| `POST`/`DELETE` | `/api/documents/{id}/lock` | Aus-/Einchecken (Sperre) |
| `POST` | `/api/documents/lifecycle` | Statuswechsel (Submit, Reject, Release, Revise, Obsolete) für ein oder mehrere Dokumente |
| `GET` | `/api/documents/{id}/preview?version=` | Vorschaubild (PNG) |
| `GET` | `/api/documents/{id}/drawings` | Zeichnungen eines Modells bzw. Modelle einer Zeichnung, mit „aktuell“ und Hauptmodell |
| `GET` | `/api/documents/{id}/sheets?version=` | Blätter einer Zeichnung |
| `GET`/`PUT` | `/api/documents/{id}/fields` | PDM-Felder mit Herkunft und Abgleich / manuelle Felder setzen |
| `GET`/`POST`/`PUT` | `/api/projects` | Projekte (Zuordnung über den Auftragsordner) |
| `GET` | `/api/fields` | Felddefinitionen mit Inventor-/HiCAD-Ziel |
| `POST` | `/api/numbers/{key}/next` | Nummernkreis (z. B. `25031` → `25031_01`) |
| `GET` | `/api/audit` | Protokoll |

> Hinweis: Konzept und Prüfprotokolle enthalten Auftragsnummern, Kundennamen und lokale Pfade. Vor dem Hochladen auf einen öffentlichen Server prüfen.
