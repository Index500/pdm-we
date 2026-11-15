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
| `src/Pdm.Setup` | Setup (eine exe): Server als Windows-Dienst, Explorer, PostgreSQL/SQLite, Firewall, Update, Deinstallation; Probeinstallation `/sandbox` |
| `build/Build-Setup.ps1` | Baut `artifacts\PDM-WE-Setup-<Version>.exe` (Tests, Veröffentlichen, Prüfsumme) |
| `src/Pdm.Worker` | Worker (Job-Server): erzeugt mit Inventor PDF (gestempelt), DWG, STEP und DXF-Abwicklung; läuft in der Benutzersitzung des CAD-Rechners |
| `src/Pdm.Explorer` | PDM-Explorer (WPF): Projekte, Suche mit Miniaturen, Vorschau, PDM-Felder, Versionen, Referenzen, Verwendungsnachweis, Zeichnungen, Blätter, Protokoll, Einchecken, Aus-/Einchecken, Freigabe |
| `tests/Pdm.Client.Windows.Tests` | Tests der Windows-Bausteine (Vorschau, Arbeitsbereich, Check-in-Vorbereitung) |
| `tests/Pdm.Setup.Tests` | Tests des Setups (Probeinstallation, Einstellungen, Deinstallation, Kommandozeile) |
| `tests/Pdm.Worker.Tests` | Tests des Workers ohne Inventor (PDF-Stempel, Referenzzuordnung, Auftragsordner) |
| `tests/Pdm.Server.Tests` | End-to-End-Tests: echte Client-Bibliothek gegen echten Server |
| [src/HiCad.PdmSpike](src/HiCad.PdmSpike/README.md) | Technischer Spike HiCAD 2026 inkl. Prüfprotokoll |
| [src/Inventor.PdmSpike](src/Inventor.PdmSpike/README.md) | Technischer Spike Inventor 2025 inkl. Prüfprotokoll |

## Stand (15.11.2026, Version 0.31.0)

- Konzept v0.3, beide CAD-Anbindungen technisch nachgewiesen
- **Phase 1 (Kern & Tresor) begonnen:** Server mit Datenmodell, inhaltsadressiertem Tresor, transaktionalem Check-in, Versionen, Referenzen „wie gespeichert“, Verwendungsnachweis, Sperren, Nummernkreisen und Protokoll. Rauchtest mit Windows-Anmeldung und echten Inventor-Dateien bestanden.
- **Freigabe- und Änderungswesen:** In Arbeit → In Prüfung → Freigegeben (Index 001, 002, …; Buchstaben einstellbar über `Pdm:Lifecycle:RevisionScheme`) → Neuer Index / Ungültig. Freigegebenes ist schreibgeschützt (kein Check-in, kein Auschecken). Baugruppen nur mit freigegebenen Teilen in der referenzierten Version. Vier-Augen-Prinzip optional (`Pdm:Lifecycle:FourEyes`).
- **Explorer** als erste Oberfläche, am laufenden Server mit echten Inventor-Dateien bedient.
- **Projekte + Feld-Mapping (E1) und Vorschau (E2)** aus dem [Erweiterungsplan](docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md): Projektnummer, Kunde, Bezeichnung einmal eingeben, Dokumente werden über den Auftragsordner zugeordnet, Felder zeigen Abgleich mit der Datei; Miniaturen und Vorschau; „Einchecken …“ mit automatischen Inventor-Referenzen.
- **Zeichnungen (E3):** Modellbezug der Inventor-Zeichnung (aktuell / veraltet), Freigabe eines Modells nur zusammen mit seiner Zeichnung (abschaltbar über `Pdm:Lifecycle:RequireDrawingsWithModel`), Blätter je Version (Format, Lage, Maßstab, Ansichten). Explorer-Reiter „Zeichnungen“/„Modelle“ und „Blätter“. Praxistest mit Auftrag 25031 bestanden.
- **Installationspaket (I1):** `PDM-WE-Setup-0.5.0.exe` installiert Server (Windows-Dienst) und Explorer ohne vorinstalliertes .NET; Sichern/Wiederherstellen/Prüfen per `PdmServer.exe backup|restore|verify`. Probeinstallation bestanden, die echte Installation mit Adminrechten steht noch aus.
- **Ableitungen (E4, Version 0.6.0):** Bei Freigabe automatisch PDF + DWG (Zeichnung), STEP (Modell) und DXF-Abwicklung (Blech), manuell über „Ableiten ▾“. Der Worker erzeugt sie mit einer eigenen unsichtbaren Inventor-Instanz, stempelt PDFs (Fußzeile, „ENTWURF“ bei nicht Freigegebenem) und legt freigegebene Stände zusätzlich in den Auftragsordner. Explorer: Reiter „Ableitungen“ (aktuell/veraltet) und Fenster „Aufträge“.
- **Artikelstamm (E8, Version 0.7.0):** Jedes Inventor-Modell beschreibt automatisch einen Artikel mit eigener Nummer (A000001 …), Sachnummer aus der Datei, Benennung und Teiletyp im PDM gepflegt; Status und Index folgen dem Modell. Explorer: Reiter „Artikel“ in der Liste und im Detail.
- **Struktur und Stückliste (E9, Version 0.8.0):** Baugruppen bringen beim Einchecken ihre Struktur aus Inventor mit (Mengen, Pos.-Nr., Stücklistenstruktur). Normteile und Kaufteile werden einmal als Bibliotheksartikel geführt und in allen Aufträgen wiederverwendet. Explorer: Reiter „Struktur“ und „Stückliste“ (strukturiert oder Teileliste, CSV-Export für Excel), Verwendung je Artikel.
- **Beziehungen (E10, Version 0.9.0):** Reiter „Ziele“ und „Quellen“ zeigen je Dokument alles, worauf es verweist und was darauf verweist (Referenzen, Zeichnung ↔ Modell, Ableitungen, Artikel, Struktur). Datenblätter, Prüfberichte und Zeugnisse lassen sich frei an Dokumente oder Artikel hängen.
- **Neues Design:** Explorer im Stil des Wagner-ERP (warmes Off-White, Engineering-Tiefblau), Theme in `src/Pdm.Explorer/Theme.xaml`.
- **Umlauf-Vermerk (E5, Version 0.10.0):** Ausgaben (PDF an Fertigung, Kunde …) werden beim Ausgeben aus dem PDM vermerkt oder nachgetragen. Nach einem neuen Index zeigt das PDM, wer noch den alten Stand hat („Fertigung hat noch Index 001“); Liste „überholte Ausgaben“. Zeichnungsliste je Projekt in eure Excel-Vorlage.
- **Felder übertragen (E6, Version 0.11.0):** Projektnummer, Kunde, Projektbezeichnung, Benennung, Sachnummer und Konstrukteur aus dem PDM per Knopfdruck in die Inventor-iProperties der Dateien im Auftragsordner schreiben und neu einchecken. „Zur Prüfung“ schreibt zusätzlich den kommenden Index in den Schriftkopf (Entscheidung 14); Freigabedatum und -person stehen im PDF-Stempel.
- **Rollen und ToDo (E12, Version 0.13.0):** Rollen Konstrukteur, Prüfer, Admin (erster angemeldeter Benutzer wird Admin). „Zur Prüfung“ erzeugt eine Prüfaufgabe, Zurückweisen eine Aufgabe „Überarbeiten“; ToDo-Liste mit Zähler im Explorer, Benutzerverwaltung für den Admin.
- **Klassen, Ansichten, Mappen (E11, Version 0.14.0):** Klasse „Blechteil“ mit Material, Dicke, Oberfläche (automatisch für Blechteile), gespeicherte Ansichten mit Filtern und Spalten („Offene Freigaben“), Mappen als freie Sammlungen („Wiederholteile“).
- **Arbeitsbereich, Hinweise, Vorlagen (E13, Version 0.15.0):** ⚠ an Dokumenten (Zeichnung zeigt alten Modellstand, Ableitung veraltet, Feld weicht ab), Fenster „Arbeitsbereich“ (lokal geändert / neu / veraltet / fehlt), „Vormerken“ auf die Merkliste, „Neu aus Vorlage“ mit Projektnummer.
- **HiCAD-Plugin (E7, Version 0.16.0):** Fenster „PDM W+E“ in HiCAD mit Stand der offenen Szene im PDM, Feldern im Plankopf (PDM gegen Szene), „Felder übernehmen“, „Speichern und einchecken“ (mit Blättern und Szenenattributen) und „Zur Prüfung“ (kommender Index in den Plankopf). Ziele „Szene:_SZNATTRS..“ und **Planinhalt je Blatt** („Blatt:_SZNATTRS04“) über die Standard-Map `SchrFe_ausAttr.dat`. Das Setup installiert das Plugin nach `C:\HiCAD\exe\Plugins\PdmWE` (für Entwickler: `build\Install-HiCadPlugin.ps1`).
- **HiCAD-Ableitungen (Version 0.17.0):** PDF, DWG (je Blatt, als ZIP) und STEP aus HiCAD-Szenen – bei Freigabe automatisch oder über „Ableitungen“ im Explorer angefordert, erzeugt im HiCAD-Fenster „PDM W+E“ mit „Ableitungen erzeugen“ (HiCAD hat keinen Hintergrundbetrieb). Die Szene wird schreibgeschützt in einem eigenen Szenen-Slot geladen, die eigene Zeichnung bleibt unberührt. PDF über DWG je Blatt und die AutoCAD-Kernkonsole (Papier A4–A0 nach Blattgröße und Blattmaßstab, schwarz-weiß), mit Stempel bzw. ENTWURF wie bei Inventor; freigegebene Stände zusätzlich im Auftragsordner. Gemeinsame Teile mit dem Inventor-Worker in `src/Pdm.Derivatives`.
- **Ableitungen ohne Klick (E7c, Version 0.18.0):** Das HiCAD-Plugin arbeitet wartende HiCAD-Aufträge selbst ab, wenn 5 Minuten lang niemand Maus oder Tastatur benutzt hat und kein HiCAD-Dialog offen ist; sobald wieder jemand arbeitet, hört es nach dem laufenden Auftrag auf. Einstellbar in `client.json` mit `"HiCadAutoDeriveMinutes"` (Minuten, `0` = nur auf Knopfdruck). Die HiCAD-Warnung zu skalierten Ansichten muss dafür nicht mehr abgeschaltet werden.
- **Indextabelle (E7d, Version 0.19.0):** Bei „Zur Prüfung“ im HiCAD-Plugin wird ein Änderungstext abgefragt; der Plankopf bekommt dann die Indextabelle mit den letzten drei Indizes (Index, Datum, Änderung, Name – ältester unten, ohne Text beim ersten Index „Erstausgabe“). Datum und Name sind die von „Zur Prüfung“, so bleibt die Tabelle nach der Freigabe gleich. Der Text wird an der Version gespeichert.
- **Änderungstext im Explorer (Version 0.20.0):** Der Dialog „Zur Prüfung“ im Explorer hat ein Feld „Änderung“ (für alle Dokumente, auch Inventor); der Reiter „Versionen“ zeigt den Text je Version. Die aktuellen Inventor-Vorlagen haben keine Änderungstabelle (nur `CAK_INDEX`), deshalb wird dort nichts in die Zeichnung geschrieben.
- **HiCAD-Teile als Artikel (E7e, Version 0.21.0):** Beim Einchecken einer Szene übernimmt das Plugin die Teile: jede Position wird ein Artikel mit Sachnummer „Auftrag-Position“ (z. B. 26001-1002), Benennung und Werkstoff; Normteile werden gemeinsame Bibliotheksartikel. Status und Index folgen der Szene, in HiCAD wird nichts geschrieben (Entscheidung 15). Der Explorer zeigt Struktur und Stückliste der Szene (mit Werkstoff, auch im CSV).
- **DXF-Abwicklungen aus HiCAD (E7f, Version 0.22.0):** Für Szenen mit Blechen (HiCAD-Blechteile und Stahlbaubleche/Brennteile) erzeugt das Plugin je Position eine DXF-Abwicklung, bei Freigabe automatisch oder über „Ableitungen“; im PDM als ZIP, im Auftragsordner einzeln, mit Stückzahl, Dicke und Werkstoff je Position im Auftragshinweis.
- **Mehrstufige HiCAD-Stückliste (E7g, Version 0.23.0):** Das Plugin merkt sich beim Einchecken, in welcher Szenen-Baugruppe (mit Positionsnummer) jedes Teil und Normteil steckt. Struktur und strukturierte Stückliste zeigen dann die Ebenen wie in HiCAD (eingerückt, Menge je Baugruppe), die Teileliste löst die Baugruppen auf und multipliziert die Mengen; die CSV hat eine Spalte „Ebene“. Baugruppen ohne Position wirken wie Phantome. Praxistest an einer Kopie von BV TAXI NAGEL: 190 Positionen, davon 145 in 24 Baugruppen, bis zu 4 Ebenen. Bestehende Szenen werden mehrstufig, sobald sie einmal neu eingecheckt sind (API-Stufe 15).
- **Planinhalt je Blatt (E7h, Nachweis):** Jedes Blatt einer HiCAD-Szene behält seinen eigenen Planinhalt, auch nach dem Speichern in HiCAD, nach einem Blattwechsel und nach dem Neuladen. Die frühere Vermutung, HiCAD überschreibe beim Speichern alle Planköpfe mit dem Wert des aktiven Blatts, ist widerlegt. Abnahme an einer Kopie von BV TAXI NAGEL: zwei verschiedene Planinhalte im PDM → „Felder übernehmen“ → einchecken → PDF mit 2 Seiten, jede mit ihrem eigenen Text. Keine Codeänderung, keine Änderung an HiCAD-Dateien.
- **Probelauf im Echtbetrieb (Versionen 0.24.0 und 0.25.0):** Testauftrag „26099 - PDM Probelauf“ (Kopie von BV TAXI NAGEL) auf dem installierten System 0.23.0: Projekt im Explorer angelegt, Planinhalte je Blatt im PDM gepflegt, im Plugin „Felder übernehmen“ → einchecken → „Zur Prüfung“ (Indextabelle „001 · Erstausgabe“) → im Explorer freigegeben → PDF, DWG und STEP fertig und im Auftragsordner. **Behoben:** DXF scheiterte mit HTTP 500 (Hinweis länger als 4000 Zeichen, PostgreSQL lehnt ab; SQLite in den Tests prüft das nicht) – Server kürzt, Plugin behält je Position **eine** DXF (115 → 41) und fasst Kopien im Hinweis zusammen; HiCAD-Szene zeigte dauerhaft „PDM-Feld weicht ab“ (Felder ohne Szenen-/Blattziel werden nicht mehr abgeglichen); Szenenartikel bekamen das später angelegte Projekt erst beim nächsten Check-in; veralteter Statustext nach „Felder speichern“. Mit 0.24.0 lief DXF durch. **0.25.0:** HiCAD meldet weitere Blech-Instanzen mit Position 0, die Position steht im Dateinamen (`0xBl 15_Pos--102.dxf`) → je Position eine DXF (TAXI NAGEL: 115 → 22, davon 5 mit abweichendem Maß); im Auftragsordner bleibt eine alte Datei nur, wenn derselbe Name mit gleichem Inhalt wieder entsteht. **Logo im Plankopf:** HiCAD lässt das Bitmap-Logo beim DWG-Export weg, die PDF entstand ohne Logo → das Plugin setzt `plankopf-logo.png` (neben `client.json`, oder `PlotLogo` in `client.json`) mit PdfSharp an die Stelle im W+E-Plankopf (vermessen an der von HiCAD gedruckten PDF; nur wenn „Planinhalt/Bauabschnitt“ in der Zeichnung steht). **Maßstab:** „Felder übernehmen“ schrieb über die API den Blattmaßstab 1:1 in den Plankopf statt 1:75 → das Plugin füllt mit einer Kopie der HiCAD-Map, die den Maßstab aus `PDM_MASSSTAB` liest, und setzt ihn je Blatt auf den häufigsten Ansichtsmaßstab. **Stempel** steht auf gedrehten Seiten (HiCAD-Querformat) jetzt unten links statt senkrecht am rechten Rand. **Offen:** keine Vorschau für HiCAD-Szenen; Szenen, die mit 0.23/0.24 ausgefüllt wurden, tragen 1:1, bis „Felder übernehmen“ erneut läuft.
- **Setup 0.25.1:** Ein versehentlich gestartetes altes Setup (0.5.0) brach beim Update ab und ließ `PdmServer.exe` ohne `PdmServer.dll` zurück; das Setup 0.25.0 scheiterte dann an der Sicherung vor dem Update. Ein Server-Programmordner ohne exe **oder** dll gilt jetzt als unvollständig, und das Setup verwendet wie vorgesehen die Sicherung, die nach dem letzten Serverlauf entstanden ist.
- **Vorschau für HiCAD-Szenen (E7i, Version 0.26.0):** Beim Einchecken aus HiCAD erzeugt das Plugin ein Vorschaubild der aktiven Ansicht (HiCAD-`SnapShot`, 512 Pixel, weißer Grund) und gibt es mit; der Explorer zeigt es als Miniatur und Vorschau. Der Windows-Vorschau-Handler von HiCAD bleibt aus (liefert für Szenen ohne eingebettetes Bild ein Werbebild). Bestehende Szenen bekommen die Vorschau beim nächsten Check-in.
- **Kopie erst nach Abschluss (Version 0.27.0):** Plugin und Worker kopieren Ableitungen erst in den Auftragsordner, wenn der Server den Auftrag angenommen hat; der Hinweis nennt vorher nur den Zielordner. Ein gescheiterter Abschluss hinterlässt keine Dateien mehr im Auftragsordner (Befund Probelauf 1), ein Fehler beim Kopieren wird protokolliert, ohne den fertigen Auftrag als gescheitert zu melden.
- **Stückliste als Excel (E14, Version 0.28.0):** Im Reiter „Stückliste“ des Explorers „Als Excel …“: strukturiert (eingerückt je Ebene, Baugruppen fett) oder als Teileliste, mit Kopf (Auftrag, Kunde, Bezeichnung, Dokument, Version/Index, Datum, Ersteller) und den Spalten Ebene, Pos., Menge, Gesamt, Benennung, Sachnummer, Werkstoff, Normbezeichnung, Artikel, Teiletyp. Eine eigene Vorlage `Stueckliste_Vorlage.xlsx` (im Auftragsordner unter 06_Zeichnungen oder in `ProgramDataPDM W+EVorlagen`) wird nach Beschriftungen gefüllt: Kopfwerte rechts neben „Auftrag Nr.:“, „Kunde:“ …, Spalten über die Überschriftenzeile mit „Pos.“; die Vorlage bleibt unverändert. Ohne Vorlage entsteht eine schlichte Liste im Stil der Zeichnungsliste.
- **Farbige PDFs je Projekt (Version 0.29.0):** Im Projektdialog „PDFs farbig (sonst schwarz-weiß)“ (Projektattribut `PDM:PdfFarbig`). Der Server gibt die Einstellung mit jedem Auftrag mit (`JobWork.Color`): HiCAD plottet mit „Farben wie gezeichnet“ statt `monochrome.ctb` und setzt dabei Gelb (Text und Maße, in HiCAD auf schwarzem Grund) wie im HiCAD-Druck auf Schwarz; Inventor exportiert ohne „Alle Farben als Schwarz“. Ohne Haken bleibt alles wie bisher.
- **Logo auch in der DWG (Version 0.30.0):** Nach dem DWG-Export hängt das Plugin das Logo als Bild in den W+E-Plankopf jeder Blatt-DWG (gleiche Lage wie in der PDF) und speichert sie; der Bildverweis ist relativ (`plankopf-logo.png` neben der DWG), die PNG liegt in der ZIP im PDM und neben den DWGs im Auftragsordner. Der Bildrahmen wird nur am Bildschirm gezeigt, nicht gedruckt (`IMAGEFRAME 2` in der DWG).
- **Sicherung geprüft (Version 0.31.0):** Die jüngste Sicherung des echten Systems (PostgreSQL-Dump und Tresor) wurde mit `PdmServer.exe restore` in einen eigenen, leeren PostgreSQL-Cluster und einen Test-Tresor zurückgespielt (Produktivsystem unberührt): 11 Inhalte geprüft, keiner fehlt oder ist beschädigt; ein Testserver darauf zeigte dieselben Dokumente, Versionen, Prüfsummen, Stückliste (205 Zeilen), Ableitungen und Felder wie das laufende System, die Szene kam Byte für Byte zurück. **Lücke:** Es war keine tägliche Sicherung eingerichtet – nur die Sicherungen vor Updates auf demselben Laufwerk. Ab 0.31.0 bietet das Setup beim Update „Tägliche Sicherung – jetzt einrichten“ mit Ziel und Uhrzeit an, solange keine eingerichtet ist.
- **204 Tests grün** (129 Server-E2E, 34 Windows-Client, 19 Worker, 22 Setup), Build ohne Warnungen.

## Bauen, testen, starten

```powershell
dotnet build PdmWE.slnx
dotnet test PdmWE.slnx
dotnet run --project src/Pdm.Server --launch-profile http
```

Setup bauen (Ergebnis in `artifacts\`, unsigniert):

```powershell
powershell -ExecutionPolicy Bypass -File build\Build-Setup.ps1
```

Explorer starten (Server muss laufen): `dotnet run --project src/Pdm.Explorer`. Andere Serveradresse: `--server=http://…` oder Umgebungsvariable `PDM_SERVER`.

Der Entwicklungsserver läuft dann unter `http://localhost:5190` (Port 5189 gehört dem installierten Dienst `PdmWE`; `dotnet run --project src/Pdm.Explorer` verbindet sich über `Properties/launchSettings.json` mit 5190). Im Entwicklungsmodus nutzt er SQLite und einen Tresor unter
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
| `GET`/`PUT` | `/api/articles`, `/api/articles/{id}` | Artikel suchen, mit Dokumenten, Zeichnungen und Verwendung anzeigen, Stammdaten ändern |
| `GET`/`POST` | `/api/documents/workspace?folder=…`, `/api/bookmarks` | Stand der Dokumente eines Auftragsordners für den Abgleich, Vormerken |
| `GET`/`PUT` | `/api/classes`, `/api/documents/{id}/class` | Klassen mit Feldern (Admin), Klasse eines Dokuments |
| `GET`/`PUT`/`DELETE` | `/api/views`, `/api/collections`, `/api/collections/{id}/add\|remove` | Gespeicherte Ansichten, Mappen |
| `GET`/`PUT` | `/api/me`, `/api/users` | Angemeldeter Benutzer mit Rollen; Benutzer und Rollen verwalten (Admin) |
| `GET`/`POST` | `/api/tasks`, `/api/tasks/count`, `/api/tasks/{id}/done` | Meine Aufgaben (ToDo), Zähler, von Hand erledigen |
| `POST` | `/api/documents/transfer-plan` | Welche PDM-Felder je Dokument in die Datei übertragen werden müssen (E6) |
| `POST`/`GET` | `/api/issues`, `/api/documents/{id}/issues`, `/api/issues/outstanding`, `/api/issues/recipients` | Ausgabe vermerken, Umlauf eines Dokuments, überholte Ausgaben, Empfänger-Vorschläge |
| `GET` | `/api/projects/{id}/drawing-list` | Zeichnungsliste eines Projekts |
| `GET` | `/api/documents/{id}/relations`, `/api/articles/{id}/relations` | Ziele und Quellen eines Dokuments bzw. Artikels |
| `POST`/`DELETE` | `/api/relations`, `/api/relations/{id}` | Freie Verknüpfung (Datenblatt, Prüfbericht …) anlegen bzw. lösen |
| `GET` | `/api/documents/{id}/structure`, `/api/documents/{id}/bom?mode=Structured\|PartsOnly` | Modellstruktur (Baum) und Stückliste einer Baugruppe |
| `POST` | `/api/derivatives` | Ableitungen anfordern (ohne Formate: Standard je Dokumentart) |
| `GET` | `/api/documents/{id}/derivatives` | Ableitungen eines Dokuments mit „aktuell/veraltet“ |
| `GET` | `/api/jobs?documentId=&open=` | Aufträge; `POST /api/jobs/{id}/cancel` bricht einen wartenden ab |
| `POST` | `/api/worker/claim`, `/api/worker/jobs/{id}/complete` bzw. `/fail` | Schnittstelle für den Worker |
| `GET`/`PUT` | `/api/documents/{id}/fields` | PDM-Felder mit Herkunft und Abgleich / manuelle Felder setzen |
| `GET`/`POST`/`PUT` | `/api/projects` | Projekte (Zuordnung über den Auftragsordner) |
| `GET` | `/api/fields` | Felddefinitionen mit Inventor-/HiCAD-Ziel |
| `POST` | `/api/numbers/{key}/next` | Nummernkreis (z. B. `25031` → `25031_01`) |
| `GET` | `/api/audit` | Protokoll |

> Hinweis: Konzept und Prüfprotokolle enthalten Auftragsnummern, Kundennamen und lokale Pfade. Vor dem Hochladen auf einen öffentlichen Server prüfen.
