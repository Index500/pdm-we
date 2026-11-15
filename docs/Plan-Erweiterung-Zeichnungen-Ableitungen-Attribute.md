# Erweiterungsplan: Zeichnungen, Ableitungen, Vorschau, Eigenschaften, Projekte

**Stand:** 10.11.2026 · **Status:** Plan zur Abstimmung · Bezug: [PDM-Konzept.md](../PDM-Konzept.md), Phase 1 (Server, Tresor, Check-in, Freigabe, Explorer) ist umgesetzt. Neu: [§8 Abgleich mit HELiOS Desktop](#8-abgleich-mit-helios-desktop) mit den Etappen E8–E13 und [§9 Installation als Windows-Programm](#9-auslieferung-installation-als-windows-programm) mit Etappe I1.

---

## 1. Anforderungen

| # | Anforderung (so formuliert) | Kurzname |
|---|---|---|
| A1 | Zeichnungsdateien wie die Inventor-`.idw` müssen im PDM mit vorhanden sein | **Zeichnungen** |
| A2 | Aus dem PDM heraus muss die Erzeugung von **PDF, DWG und STEP** möglich sein | **Ableitungen** |
| A3 | Vermerk, **dass** eine PDF/DWG erzeugt wurde, damit man immer sieht, **welche Version aktuell im Umlauf** ist | **Umlauf-Vermerk** |
| A4 | Benutzerdefinierte **iProperties im PDM eingeben** und **in die Bauteile übertragen** | **Eigenschaften (Inventor)** |
| A5 | HiCAD: Parameter im PDM eingeben und **blattspezifisch** übertragen | **Parameter (HiCAD)** |
| A6 | **Projekte** im PDM anlegen; die **Projektnummer in fest definierte Felder** übertragen, damit sie nicht immer wieder eingegeben werden muss | **Projekte** |
| A7 | **Ansichtsfenster**: im PDM nicht nur den Namen, sondern das Bauteil als **Miniaturansicht** sehen | **Vorschau** |

---

## 2. Was bereits belegt ist (Prüfungen vom 09.11.2026)

| Thema | Befund | Quelle |
|---|---|---|
| Zeichnung ↔ Modell (Inventor) | Die `.idw` referenziert Baugruppe **und** Bauteile (`25031.idw` → `25031.iam`, `Blech_1000.ipt`, `Blech_1001.ipt`). Das ist offline über Apprentice lesbar. Die Zeichnung hat mehrere Blätter (2). | Apprentice-Test an Testkopie |
| Schriftkopf-Daten (Inventor) | Stehen **in der Zeichnung selbst**: `BENENNUNG1` (Kunde), `BENENNUNG2` (Projekt), `BENENNUNG3` (Inhalt), `CAK_INDEX` (Index, **numerisch** `001`), `Part Number`. Ältere Vorlagen haben eine Änderungstabelle `AENDR3–7`, `DAT_AENDR3–7`, `NAM_AENDR3–7`. | Apprentice, Spike Inventor |
| iProperties schreiben (offline) | Funktioniert per Apprentice (`FlushToFile`), **ohne** Versionsmigration (2024er-Datei bleibt 2024). | Spike Inventor |
| Ableitungen Inventor | PDF/DWG/STEP über die Translator-Add-ins, dafür ist ein **laufendes Inventor** nötig. COM-Start unsichtbar in 11,6 s belegt. **Modale Dialoge** trotz `SilentOperation` müssen überwacht werden. | Live-Test Inventor |
| Automatik beim Speichern | Inventor speichert die `.idw` beim Speichern der Baugruppe mit (vermutlich iLogic/MuM-Multitool). | Live-Test Inventor |
| HiCAD Blatt-Attribute | `ISD.CAD.Views.DrawingSheet.AttributeSet` existiert, also **Attribute je Blatt**. Zusätzlich `TitleBlock.Fillout(…, DrawingSheet)` und `FilloutFromPDM` (Schriftkopf je Blatt füllen). | HiCAD-API-Doku |
| HiCAD Attribute schreiben | Per Plugin belegt, dauerhaft in der `.SZA`. | Spike HiCAD |
| HiCAD Export | `FileIO.Save(pfad, Einstellungen)` mit `StepExportSettings` (**STEP**) und `DXFDWGSettings` (**DWG/DXF**). ⚠️ **Für 2D-PDF der Blätter wurde keine Exportklasse gefunden** (nur 3D-PDF). | HiCAD-API-Doku |
| Vorschau Inventor | Das **Windows-Vorschaubild** (`IShellItemImageFactory`) liefert für `.iam`, `.ipt`, `.idw` 256×256 px in **79–226 ms ohne laufendes Inventor**. Die Bilder zeigen 3D-Modell bzw. Zeichnungsblatt. | Test an Testkopie |
| Vorschau HiCAD | Für `.SZA` gibt es kein Windows-Vorschaubild. Die HiCAD-API hat `SnapShot.Save(pfad, breite, höhe, …, Format)` → Plugin erzeugt beim Speichern ein PNG. | Test + API-Doku |
| Heutige Praxis | Im Auftragsordner liegen `25031_rev.001.pdf` (PDF von Hand, Index im Namen) und `Zeichnungsliste_Vorlage.xlsx`. | Dateisystem |

---

## 3. Fachliches Zielbild

### 3.1 Projekte (A6) – zuerst, weil alles andere daran hängt

- **Projekt** = Auftrag: `Projektnummer` (z. B. `25031`, eindeutig), `Kunde`, `Bezeichnung`, `Status` (offen/abgeschlossen), frei konfigurierbare Zusatzfelder.
- Jedes Dokument gehört zu **einem** Projekt. Die Zuordnung ergibt sich beim Check-in automatisch aus dem Ordner (`25031/...`) oder aus der Auswahl im Explorer.
- **Nummernkreis je Projekt** existiert schon (`25031_01`, `25031_02` …) und wird an das Projekt gebunden.
- **Fest definierte Felder:** Projektwerte werden über ein **Feld-Mapping** automatisch in Inventor-iProperties und HiCAD-Attribute geschrieben (§3.5). Man gibt sie **einmal** im Projekt ein.

### 3.2 Vorschau (A7) – schneller Gewinn

- Bei jedem Check-in entsteht ein **Vorschaubild (PNG, 256 px)** je Version. Es wird im Tresor abgelegt und an der Version vermerkt.
  - Inventor (`.ipt/.iam/.idw/.dwg`): Windows-Vorschaubild, erzeugt **im Client beim Check-in**, also ohne Job-Server.
  - HiCAD (`.SZA`): `SnapShot` im Plugin beim Speichern (Gesamtansicht), optional je Blatt.
- **Explorer:** Vorschaubereich neben den Details, Miniatur in der Trefferliste (umschaltbar Liste/Kacheln), Vorschau je Version im Reiter „Versionen“.
- **Ausbaustufe (später):** PDF-Ansicht der Zeichnung im Explorer (WebView2) und eine drehbare 3D-Ansicht (aus STEP → glTF).

### 3.3 Zeichnungen (A1)

- Eine Zeichnung ist ein **eigenes Dokument** (Art `Drawing`: `.idw`, `.dwg`, bei HiCAD das Blatt innerhalb der `.SZA`). Die Verknüpfung **Zeichnung → Modell** ergibt sich aus den Referenzen, die beim Check-in ohnehin gespeichert werden.
- **Einchecken:** Wird ein Modell eingecheckt, nimmt der Client die zugehörigen Zeichnungen aus dem Arbeitsbereich **mit**. Das passt zu der beobachteten Inventor-Automatik, die die `.idw` beim Speichern mitspeichert.
- **Freigabe-Regel (neu):** Modell und Zeichnung werden **gemeinsam** freigegeben. Gibt man ein Modell frei, dessen Zeichnung noch „in Arbeit“ ist, kommt ein Hinweis bzw. eine Sperre (einstellbar).
- **HiCAD:** Die `.SZA` bleibt **ein** Dokument. Die **Blätter** werden als Unterobjekte geführt (Blattnummer, Name, Blatt-Attribute, z. B. Blatt „1000“ = Werkstattzeichnung Pos. 1000).
- **Explorer:** neuer Reiter **„Zeichnungen“** am Modell, und am Zeichnungsdokument der Reiter **„Zeigt Modell“**.

### 3.4 Ableitungen (A2) und Umlauf-Vermerk (A3)

**Ableitung** = aus einer **bestimmten Dokumentversion** erzeugte Datei (PDF, DWG, STEP, später DXF/DSTV-NC).

| Merkmal | Inhalt |
|---|---|
| Quelle | Dokument + **exakte Version** + **Index**, aus dem sie erzeugt wurde |
| Format, Datei | z. B. `25031_rev.001.pdf` (Namensschema einstellbar, Standard wie heute: `<Datei>_rev.<Index>.<Format>`) |
| Erzeugt | wann, von wem, wie (manuell / automatisch bei Freigabe), mit welcher Inventor-/HiCAD-Version |
| **Gültigkeit** | **aktuell**, solange die Quelle keine neuere freigegebene Version hat. Sonst automatisch **veraltet** |
| Stempel im PDF | Fußzeile wird beim Erzeugen eingebrannt: *„PDM W+E · D000001 · Index 001 · freigegeben 09.11.2026 von mwagn“*. Bei Ableitungen aus nicht freigegebenen Versionen zusätzlich das Wasserzeichen *„ENTWURF – nicht für die Fertigung“* (entschieden 10.11.2026) |

**Erzeugen aus dem PDM:**
- Explorer → Dokument(e) markieren → **„Ableiten → PDF / DWG / STEP“** → Auftrag an den Job-Server (§4.3) → Status sichtbar (wartet / läuft / fertig / Fehler).
- **Automatisch bei Freigabe** (entschieden 10.11.2026): Zeichnung → PDF + DWG, Modell → STEP, Blechteil → DXF-Abwicklung. Zusätzlich als Kopie in den Auftragsordner.

**Umlauf-Vermerk („was ist im Umlauf?“):**
- **Ausgabe** = Vermerk, dass eine Ableitung **herausgegeben** wurde: an wen (Fertigung, Kunde, Lieferant, frei), wann, von wem, wie (Download, E-Mail, Druck), Zweck.
- Ausgaben entstehen automatisch beim Herunterladen/Versenden aus dem PDM, manuell nachtragbar.
- **Anzeige je Dokument:** *„Im Umlauf: Index A (PDF vom 09.11.), ausgegeben an Fertigung, Kunde“*. Wird Index B freigegeben, sind diese Ausgaben **überholt**. Das PDM listet, **wer informiert werden muss**.
- **Übersicht im Explorer:** „Überholte Ausgaben“ = alle Empfänger, die noch einen alten Stand haben. Daraus lassen sich auch die heutige **Zeichnungsliste** und ein Ausgabeprotokoll je Projekt erzeugen (Excel/PDF).

### 3.5 Eigenschaften und Parameter (A4, A5)

**Felddefinitionen** (einmal eingerichtet, ohne Programmierung änderbar):

| Merkmal | Beispiel |
|---|---|
| Schlüssel, Bezeichnung | `projektnummer`, „Projektnummer“ |
| Ebene | Projekt · Dokument · **Blatt** (HiCAD/Inventor-Blatt) |
| Typ | Text, Zahl, Datum, Auswahlliste (z. B. Werkstoff), Pflichtfeld ja/nein |
| **Ziel Inventor** | iProperty-Satz + Name, z. B. `Inventor User Defined Properties / BENENNUNG1`; Ziel: Modell, Zeichnung oder beides |
| **Ziel HiCAD** | Szenen-Attribut, Teil-Attribut oder **Blatt-Attribut** + Name (z. B. `$BB`) |
| Herkunft | manuell, **aus Projekt geerbt**, aus PDM-Daten (Index, Freigabedatum, Freigegeben von, Dokumentnummer) |

**Vorschlag für die fest definierten Felder** (Namen aus euren Vorlagen. Die HiCAD-Namen der Schriftkopf-Felder sind noch zu ermitteln, siehe S1):

| PDM-Feld | Herkunft | Inventor (Modell + Zeichnung) | HiCAD |
|---|---|---|---|
| Projektnummer | Projekt | `Project` (Design Tracking) | Szene + Blatt: *Name aus S1* |
| Kunde | Projekt | `BENENNUNG1` | Blatt: *S1* |
| Projektbezeichnung | Projekt | `BENENNUNG2` | Blatt: *S1* |
| Inhalt / Benennung | Dokument | `BENENNUNG3` | Teil `$BB` bzw. Blatt: *S1* |
| Sachnummer | Dokument | `Part Number` | Teil: neues Attribut, z. B. `$PDM_SACHNR` |
| Index | PDM (Freigabe) | `CAK_INDEX` | Blatt: *S1* |
| Freigabedatum, Freigegeben von | PDM (Freigabe) | `DAT_AENDRx`, `NAM_AENDRx` bzw. `Engr Date Approved`, `Engr Approved By` | Blatt: *S1* |
| Konstrukteur | Check-in | `Designer` | Szene: *S1* |

**Eingabe im PDM:** Reiter „Eigenschaften“ im Explorer wird **editierbar**: Werte ändern, Mehrfachauswahl (z. B. „Werkstoff“ für 20 Teile), Pflichtfelder markiert, geerbte Projektwerte grau mit Quelle.

**Übertragen in die Dateien.** Hier liegt die wichtigste technische Entscheidung, nämlich *wo* geschrieben wird:

| Weg | Wie | Eignung |
|---|---|---|
| **A: Server-Auftrag (Job)** | Job-Server holt die Datei aus dem Tresor, schreibt per **Apprentice** (Inventor) und checkt sie als **neue Version** ein | ✅ **Inventor**, belegt, ohne Versionsmigration, ohne Inventor-Lizenz. Nur bei Status „in Arbeit“ und nicht von anderen ausgecheckt. |
| **B: beim Öffnen im CAD (Add-in)** | Werte werden als „ausstehend“ markiert. Das Add-in schreibt sie beim nächsten Öffnen/Auschecken ins Modell, gespeichert wird beim nächsten Check-in | ✅ **HiCAD** (Plugin-Schreiben belegt; HiCAD-Hintergrundbetrieb noch unbelegt). Auch für Inventor als Ergänzung. |

Jeder Wert hat einen **Übertragungsstatus**: *ausstehend → übertragen in Version n* bzw. *Fehler*. Im Explorer sichtbar, damit klar ist, ob Datei und PDM übereinstimmen.

**HiCAD blattspezifisch (A5):** Werte mit Ebene „Blatt“ werden je Blatt der `.SZA` gepflegt (Tabelle Blatt × Feld im Explorer). Das Plugin schreibt sie in `DrawingSheet.AttributeSet` und ruft `TitleBlock.Fillout(…, sheet)` auf, damit der Schriftkopf sofort stimmt. Blattübergreifende Werte (Projekt, Kunde) werden automatisch in **alle** Blätter übernommen.

---

## 4. Technische Umsetzung

### 4.1 Datenmodell (neue Tabellen / Felder)

| Tabelle | Wichtigste Felder |
|---|---|
| `projects` | Id, Number (eindeutig), Name, Customer, Status, Attributes (JSON), CreatedAt/By |
| `documents` (+) | ProjectId |
| `document_versions` (+) | PreviewHash (PNG im Tresor) |
| `sheets` | DocumentVersionId, Index, Number, Name, Attributes (JSON) |
| `attribute_definitions` | Key, Label, Level (Project/Document/Sheet), Type, Choices, Required, InventorTarget, HiCadTarget, Source |
| `attribute_values` | Ebene + Bezug (Projekt/Dokument/Blatt), Key, Value, Status (Pending/Applied/Failed), AppliedInVersion, ChangedAt/By |
| `derivatives` | SourceVersionId, Format, FileName, BlobHash, Revision, Stamp, CreatedAt/By, JobId, **IsCurrent** (berechnet) |
| `distributions` | DerivativeId, Recipient, Channel, Purpose, IssuedAt/By, SupersededAt, NotifiedAt |
| `jobs` | Type (Preview/Derive/ApplyProperties/HiCadSheets), Payload (JSON), Status, Worker, Attempts, Created/Started/Finished, Error, ResultRef |

### 4.2 API (Auszug)

`/api/projects` (CRUD) · `/api/attributes/definitions` · `PUT /api/documents/{id}/attributes` · `PUT /api/documents/{id}/sheets/{n}/attributes` · `POST /api/derivatives` (Formate, Dokumente) · `GET /api/documents/{id}/derivatives` · `POST /api/derivatives/{id}/distributions` · `GET /api/distributions/superseded` · `/api/jobs` (Abholen, Ergebnis melden: nur für Worker)

### 4.3 Job-Server („Worker“)

```
PDM-Server ──(Auftrag)──▶ Worker (Windows-Dienst/Programm auf einem Rechner mit Inventor bzw. HiCAD)
   ▲                         │  holt Datei(en) + Referenzen aus dem Tresor in einen Arbeitsordner
   │                         │  Inventor: Apprentice (Eigenschaften) bzw. Inventor per COM (PDF/DWG/STEP)
   │                         │  HiCAD:   Plugin-/Batch-Modus (STEP/DWG; PDF siehe Risiko R2)
   └──(Ergebnis, Hash)───────┘  lädt Ergebnis hoch → Server legt Ableitung/neue Version an
```

- **Eine** Inventor-Instanz wird wiederverwendet (Start 11,6 s, danach je Ableitung Sekunden).
- **Dialog-Überwachung** (aus dem Live-Test): reine OK-Meldungen protokollieren und bestätigen, bei anderen Dialogen Abbruch mit Fehlermeldung am Job. Zeitlimit je Job, Neustart von Inventor bei Hängern.
- **Einstieg für einen kleinen Betrieb:** Worker läuft **auf dem CAD-Arbeitsplatz** in der Benutzersitzung (keine Zusatzlizenz, kein Server). Später ein eigener Rechner, sobald die Lizenzfrage geklärt ist (R1).
- Codebasis: der COM-Beobachter und `Run-LiveTest.ps1` aus dem Spike (Start, Dialoge, Prüfsummen).

### 4.4 Explorer (Oberfläche)

```
┌ Projekte ───────┐┌ Dokumente (Liste | Kacheln) ──────────────────┐┌ Vorschau ──────────┐
│ ▸ 25031 Günster ││ [▣] D000001 25031.iam   Freigegeben A  v1     ││  [ 256 px Bild ]   │
│ ▸ 25033 EWM     ││ [▣] D000004 25031.idw   Freigegeben A  v1     ││ D000001 25031.iam  │
│ + Neues Projekt ││ [▣] D000002 Blech_1000  In Arbeit   -  v2     ││ Index A · 09.11.26 │
└─────────────────┘└───────────────────────────────────────────────┘└────────────────────┘
 Reiter: Eigenschaften (editierbar) | Blätter | Zeichnungen | Ableitungen & Umlauf | Versionen | Referenzen | Verwendet in | Protokoll
 Aktionen: … | Ableiten ▾ (PDF, DWG, STEP) | Ausgeben … | Eigenschaften übertragen
 Statusleiste: 2 Aufträge laufen · 1 überholte Ausgabe
```

---

## 5. Etappen

Reihenfolge nach Nutzen und Risiko: zuerst sichtbarer Nutzen mit geringem Risiko, dann der Job-Server, zuletzt das Zurückschreiben.

| Etappe | Inhalt | Aufwand* | Abnahme (Beispiele) |
|---|---|---|---|
| **S1 Spike HiCAD-Blätter** | Plugin um Blattexport erweitern: Blatt-Attribute von 26001 auslesen (Namen der Schriftkopf-Felder), Schreibtest je Blatt, `TitleBlock.Fillout`, Export STEP/DWG, PDF-Weg prüfen | 3–4 Tage | Liste der echten Blatt-Attribute; Schreiben bleibt nach Neuöffnen erhalten; STEP/DWG-Datei erzeugt; Entscheidung PDF-Weg |
| **E1 Projekte + Feldmapping** | Projektstamm, Zuordnung per Ordner, Projektauswahl im Explorer, Felddefinitionen + Mapping-Tabelle, Projektwerte an Dokumenten anzeigen | 2 Wochen | Projekt 25031 anlegen, Kunde/Bezeichnung einmal eingeben, alle Dokumente zeigen sie geerbt |
| **E2 Vorschau** | PNG beim Check-in (Inventor: Windows-Vorschau im Client, HiCAD: SnapShot im Plugin), Vorschaubereich + Kacheln im Explorer | 1 Woche | Jede neue Version hat ein Vorschaubild; Explorer zeigt es ohne CAD |
| **E3 Zeichnungen** | Zeichnung als Dokumentart mit Modellbezug, Zeichnungen beim Check-in mitnehmen, Freigaberegel Modell+Zeichnung, HiCAD-Blätter als Unterobjekte | 1,5–2 Wochen | `25031.idw` erscheint am Modell unter „Zeichnungen“; Freigabe des Modells ohne Zeichnung wird gemeldet |
| **E4 Job-Server + Ableitungen** | Worker (Inventor zuerst), PDF/DWG/STEP, Stempel im PDF, manuell + automatisch bei Freigabe, Job-Status im Explorer | 3–4 Wochen | Aus dem Explorer `25031.idw` → PDF + DWG mit Stempel „Index A“; STEP aus `25031.iam`; Dialog-Hänger wird erkannt |
| **E5 Umlauf-Vermerk** | Ausgaben erfassen (Download/E-Mail/manuell), aktuell/veraltet, „überholte Ausgaben“, Zeichnungsliste je Projekt | 1–1,5 Wochen | Nach Freigabe Index B zeigt das PDM: „Fertigung hat noch Index A“ |
| **E6 Eigenschaften Inventor** | Editierbare Eigenschaften, Übertragung per Job (Apprentice) in Modell **und** Zeichnung, Übertragungsstatus | 2 Wochen | `BENENNUNG2` im PDM ändern → neue Version von `.iam` und `.idw` mit neuem Wert, Schriftkopf im PDF stimmt |
| **E7 Parameter HiCAD blattspezifisch** | Blatt-Felder im Explorer, Übertragung über das Plugin (Weg B), Schriftkopf je Blatt | 2–3 Wochen | Blatt 1000/1001 von 26001 bekommen unterschiedliche Werte, Schriftkopf aktualisiert, nach Speichern im PDM als neue Version |
| **I1 Installationspaket** | Setup-`.exe` für Windows: Server als Windows-Dienst (vorerst auf dem CAD-Rechner), Explorer, später Worker und Add-ins. Siehe **[§9](#9-auslieferung-installation-als-windows-programm)** | 2 Wochen | Frischer Windows-Rechner: Setup → Explorer → 25031 einchecken |
| **E8–E13** | Artikelstamm, Modell-/Produktstruktur, Beziehungen, Klassen/Masken/Ansichten, Workflow/ToDo/Rollen, Arbeitsbereich: siehe **[§8.4](#84-neue-etappen-e8e13)** (aus dem Abgleich mit HELiOS) | 13–17 Wochen | |

### Umsetzungsstand

| Etappe | Stand |
|---|---|
| **E1 Projekte + Feldmapping** | ✅ **10.11.2026**: Projektstamm (Nummer, Bezeichnung, Kunde, Status), automatische Zuordnung über den Auftragsordner („25031 - …“ → 25031, auch nachträglich für vorhandene Dokumente), 9 Standardfelder mit Inventor-/HiCAD-Ziel, Reiter „PDM-Felder“ mit Herkunft, Dateiwert und Abgleich (✓ stimmt / ≠ abweichend / fehlt in Datei), manuelle Felder editierbar (nur in Arbeit). Zurückschreiben in die Dateien = E6/E7. |
| **E2 Vorschau** | ✅ **10.11.2026**: PNG je Version im Tresor, Miniaturen in der Liste, Vorschaubereich im Explorer, Nachreichen für unveränderte Dateien. Dazu **„Einchecken …“ im Explorer** (Übergang bis zu den Add-ins): Inventor-Referenzen per Apprentice, z. B. nur `25031.idw` gewählt → Baugruppe + 2 Bleche automatisch mit eingecheckt. |
| **Index numerisch** | ✅ **10.11.2026** (Entscheidung 1): Freigabe vergibt `001`, `002`, … Einstellbar über `Pdm:Lifecycle:RevisionScheme` (`Numeric`/`Alpha`) und `RevisionDigits` (Standard 3). |
| **E3 Zeichnungen** | ✅ **10.11.2026** (Inventor): Modellbezug aus den Referenzen der neuesten Zeichnungsversion, `GET /api/documents/{id}/drawings` (am Modell die Zeichnungen, an der Zeichnung die Modelle, je mit „aktuell / zeigt Modellversion n“). **Freigaberegel:** Hauptmodell nur mit freigegebener oder mitfreigegebener Zeichnung, und die Zeichnung muss die aktuelle Modellversion zeigen (Code `drawings-not-released`, abschaltbar über `Pdm:Lifecycle:RequireDrawingsWithModel`). Dabei behoben: Eine veraltete Referenz fiel bisher nicht auf, wenn das Kind mitfreigegeben wurde. **Blätter** als Unterobjekte je Version (`document_sheets`, `GET /api/documents/{id}/sheets?version=`): Name, Format, Lage, Maßstab, Anzahl Ansichten; Nachreichen für unveränderte Dateien. Explorer-Reiter „Zeichnungen“/„Modelle“ und „Blätter“. **Praxistest 25031:** nur `25031.idw` gewählt → 4 Dateien, Zeichnung zeigt 3 Modelle, Blatt:1 und Blatt:2 je A3 quer 1:5 (6 bzw. 3 Ansichten). Freigabe nur der Modelle abgelehnt, mit der Zeichnung alle 4 auf Index `001`. Auftragsdateien unverändert (20 Prüfsummen). HiCAD-Blätter folgen mit S1/E7. |

| **I1 Installationspaket** | ✅ **11.11.2026** (bis auf die echte Installation, siehe unten): `PDM-WE-Setup-0.5.0.exe` (185 MB, eine Datei) aus `build\Build-Setup.ps1`. Server als Windows-Dienst `PdmWE` (virtuelles Konto `NT SERVICE\PdmWE`), Einstellungen `C:\ProgramData\PDM W+E\server.json` (nur Admins/SYSTEM/Dienst lesbar), Protokolldateien, `GET /api/info` ohne Anmeldung, Versionsprüfung im Explorer, `client.json` für Arbeitsplätze. Wartungsbefehle `PdmServer.exe backup`, `restore`, `verify`, `version`, tägliche Sicherung über die Aufgabenplanung. Setup mit Oberfläche und `/quiet`, Arten „Server und Arbeitsplatz“, „Nur Arbeitsplatz“, „Nur Server“, PostgreSQL anlegen oder SQLite, Update mit Sicherung vorher, Deinstallation per Skript (Daten bleiben). **Probelauf** (`/sandbox`, ohne Systemeingriffe): 822 Dateien installiert, installierter Server aus `C:\Windows` gestartet, Anmeldung 401/200, Sicherung und Prüfung, installierter Explorer verbunden („Server 0.5.0, Arbeitsplatz 0.5.0“). **Echte Installation auf dem CAD-Rechner (11.11.2026):** PostgreSQL-Datenbank `pdm_we` und Benutzer `pdm_app` angelegt, Dienst `PdmWE` unter `NT SERVICE\PdmWE` läuft, Firewall-Regel nur Domäne/Privat, `server.json` für normale Benutzer gesperrt, Anmeldung 401 ohne / 200 mit Windows-Konto, erster Check-in aus dem installierten Explorer. Das Passwort von `postgres` war unbekannt und wurde mit `tools\PostgreSQL-Passwort-zuruecksetzen.ps1` neu gesetzt (ERP lief weiter). **Noch offen:** Update, Deinstallation, Probe-Umzug und Test auf einem frischen Rechner. |

| **E4 Job-Server + Ableitungen** | ✅ **11.11.2026** (Inventor, Version 0.6.0): Aufträge und Ableitungen im Server (`jobs`, `derivatives`), **automatisch bei Freigabe** (Zeichnung → PDF + DWG, Modell → STEP, Blech → zusätzlich DXF; Blech erkennt der Client beim Einchecken), manuell über „Ableiten ▾“. **Worker** `PdmWorker.exe` in der Benutzersitzung (Symbol im Infobereich, Autostart): holt Aufträge, lädt die Dateien **wie gespeichert** aus dem Tresor, biegt die Referenzen per Apprentice auf diese Kopien um (sonst würde Inventor neuere Originale im Auftragsordner finden), exportiert mit einer **eigenen unsichtbaren Inventor-Instanz**, Dialog-Überwachung, Zeitlimit, Wiederholung bei Störungen. **PDF-Stempel** (Fußzeile, bei Entwürfen Wasserzeichen „ENTWURF – nicht für die Fertigung“). Freigegebene Ableitungen zusätzlich **in den Auftragsordner** (`25031_rev.001.pdf`), ältere Stände nach `Veraltet\`, nichts wird gelöscht. Explorer: Reiter „Ableitungen“ (aktuell/veraltet, Öffnen, Speichern), Fenster „Aufträge“ (wie die HELiOS-Jobübersicht). Setup installiert den Worker mit und kann ihn beim Update hinzufügen. **Praxistest** an einer Kopie von 25031: Freigabe → 7 Aufträge → PDF (2 Blätter, gestempelt), DWG (je Blatt), 3 × STEP, 2 × DXF in je ca. 1–3 s nach dem Inventor-Start (~11 s); Originale unverändert. **Noch offen:** Konvertierungsoptionen je Projekt, HiCAD (S1). |

| **E8 Artikelstamm** | ✅ **12.11.2026** (Version 0.7.0, Entscheidungen 9 und 10): Artikel mit eigener Nummer `A000001` …, Teiletyp (Produkt, Baugruppe, Teil, Normteil, Kaufteil, Sonstiges), Benennung, Sachnummer, Normbezeichnung, Projekt. **Automatisch beim Einchecken:** jedes Inventor-Bauteil und jede Baugruppe beschreibt einen Artikel (Hauptdokument); Benennung beim Anlegen aus der Datei (`Description`, sonst `BENENNUNG3`), danach im PDM gepflegt; Sachnummer (`Part Number`) bei jeder neuen Version aus der Datei. Vorhandene Modelle bekommen ihren Artikel beim Serverstart. **Status und Index folgen dem Hauptdokument**, Stammdaten nur in Arbeit änderbar. Zeichnungen hängen über den Modellbezug (E3) am Artikel. Explorer: Reiter „Dokumente | Artikel“ in der Mitte, Spalte „Artikel“, Reiter „Artikel“ rechts (Benennung, Teiletyp, Normbezeichnung, Dokumente, Zeichnungen); Suche findet auch die Artikelnummer. **Praxistest** 25031 (Kopie): A000001 Baugruppe „Disposition Diagonale“ (Sachnr. 25031), A000002/A000003 „Blech 300x350x6“/„Blech 80x120x15“ (Blech_1000/1001), Zeichnung am Artikel der Baugruppe. **Noch offen:** Normteile und Kaufteile als Artikel kommen mit der Stückliste (E9), HiCAD-Teile mit S1/E7. |

| **E9 Modell- und Produktstruktur** | ✅ **12.11.2026** (Version 0.8.0, Entscheidung 10): **Struktur aus dem CAD je Baugruppenversion**: Positionen je Kind-Datei mit Vorkommen, Stücklistenstruktur (Normal, Phantom, Referenz, Kaufteil, untrennbar) und – wenn in Inventor aktiviert – Pos.-Nr., Menge und Gesamtmenge aus der strukturierten Stückliste (Profile mit Länge, z. B. „234 mm“). Gelesen rein lesend über Apprentice (Vorkommen und `BOMViews`, die Stückliste wird nicht aktiviert). **Normteile und Kaufteile** (Stücklistenstruktur „Kaufteil“, mit Content-Center-Familie = Normteil) werden **einmal als Bibliotheksartikel** geführt, direkt freigegeben und über die Normbezeichnung bzw. Sachnummer in allen Aufträgen wiedererkannt – egal ob aus der Content-Center-Bibliothek (nicht eingecheckt) oder als Kopie im Auftrag (`03_Normteile`). Zugeschnittene Content-Center-Profile (Stücklistenstruktur „Normal“) bleiben eigene Teile mit Normbezeichnung. **Stücklisten**: strukturiert (wie im CAD, Phantom aufgelöst, Referenz weggelassen) und Teileliste (alle Ebenen, Mengen multipliziert), Export als CSV für Excel. **Verwendung** je Artikel. Unveränderte Baugruppen bekommen die Struktur beim nächsten Einchecken nachgereicht. Explorer: Reiter „Struktur“ (Baum) und „Stückliste“, „Verwendung“ im Reiter „Artikel“, Bibliotheksartikel ohne Dokument anzeigbar. **Praxistest** (Kopien): 25005 Befestigungskonsole – 5 Positionen wie in Inventor, Profil 2 Stück = 234 mm; HV-M12 Garnitur (Phantom) – Mutter und Scheibe als Normteil-Kopien, Schraube aus dem Content Center als Bibliotheksartikel; 25031 – Pos. 1/2 mit 1/2 Stück. Originale unverändert (241 Prüfsummen). **Noch offen:** Gruppenknoten und HiCAD-Struktur (S1/E7), Excel-Datei statt CSV, Produktexplorer. |

| **E10 Beziehungen (Ziele/Quellen)** | ✅ **13.11.2026** (Version 0.9.0): Einheitliche Sicht je Dokument und Artikel: **Ziele** (worauf es verweist) und **Quellen** (was auf es verweist). Die Beziehungen aus den Daten bleiben in ihren Tabellen und werden zusammengeführt: Referenz, Zeichnung ↔ Modell (mit Versionshinweis „neuere Version vorhanden“ bzw. „veraltet“), Ableitung, Bauteil-Konstruktion (Artikel ↔ Dokument), Struktur (Artikel in Baugruppe). **Freie Verknüpfungen** (Datenblatt, Prüfbericht, Zeugnis/Zertifikat, Berechnung, Sonstiges) von Dokument oder Artikel auf ein Dokument, mit Notiz, protokolliert, wieder lösbar. Explorer: Reiter „Ziele“ und „Quellen“ ersetzen „Referenzen“, „Verwendet in“ und „Zeichnungen“; Doppelklick öffnet das Gegenüber; Dialog „Verknüpfen“ mit Suche; im Reiter „Artikel“ die verknüpften Dokumente. PDF/STEP/DXF gelten beim Einchecken nur noch bei Ableitungsnamen (`_rev.`, `_ENTWURF`) als Ableitung, ein Datenblatt ist ein sonstiges Dokument. **Abnahme:** Datenblatt-PDF frei an den Artikel des Blechs gehängt (Praxistest an Kopien und Test); eine erzeugte PDF-Ableitung erscheint unter „Ziele“ der Zeichnung (Test). |
| **Design** | ✅ **13.11.2026** (Version 0.9.0): Explorer im Stil des Wagner-ERP („B-warm“: warmes Off-White, Engineering-Tiefblau `#0F4C81`, Stahl-Orange), Schriften Segoe UI Variable / Cascadia Mono / Segoe Fluent Icons. Kopf mit großer Suche, Befehlsleiste mit Symbolen, Karten-Layout, Status-Etiketten, Reiter mit Unterstrich, schlanke Bildlaufleisten; Theme zentral in `src/Pdm.Explorer/Theme.xaml`. Das Setup-Programm hat noch das alte Aussehen. |

| **E5 Umlauf-Vermerk** | ✅ **13.11.2026** (Version 0.10.0, Entscheidung 7): **Ausgabe** = welcher Stand (Index bzw. Entwurf, Version, Ableitung) an welchen Empfänger, wie (E-Mail, Download, Druck, manuell), wann, von wem, Notiz. **Ausgeben** im Explorer: gewählte Ableitung (sonst die Datei) als Outlook-Entwurf mit Anhang (gesendet wird nur in Outlook), Speichern oder Druck – dabei automatisch vermerkt; **Nachtragen** für Ausgaben außerhalb des PDM (mit Datum). **Stand je Ausgabe:** aktuell / überholt (neuer Index freigegeben, auch ohne neue Version; ausgegebener Entwurf durch neuere Version) / erledigt (derselbe Empfänger hat danach Neueres bekommen). **Anzeige:** Umlauf-Zeile im Detailkopf („Im Umlauf: Index 002 bei Fertigung · Überholt: Kunde hat noch Index 001“), Reiter „Ableitungen & Umlauf“, Hinweis „n überholte Ausgaben“ in der Statuszeile mit Liste. **Zeichnungsliste** je Projekt: füllt `Zeichnungsliste_Vorlage.xlsx` aus dem Auftragsordner (sonst `ProgramData\PDM W+E\Vorlagen`, sonst schlichtes Blatt) – Zeichnungs-Nr., Index vom, Benennung, Freigabe TB, Pausdatum, ersetzt Index vom, Bemerkungen (z. B. „Kunde hat noch Index 001“); die Vorlage bleibt unverändert, das Blatt „Fertigungssteuerung“ mit seinen Formeln bleibt erhalten. Freigabedatum und -person jetzt je Version (Bestand aus dem Protokoll nachgetragen). **Abnahme** (Praxistest an Kopie von 25031 und Test): nach Freigabe von Index 002 zeigt das PDM „Fertigung hat noch Index 001 (aktuell 002)“; nach Nachtragen der Ausgabe an die Fertigung ist sie erledigt. **Grenzen:** Ein neuer Index ohne geänderte Datei überschreibt den Index an derselben Version, „ersetzt Index vom“ bleibt dann leer. Neues Outlook (ohne COM) bekommt keinen Entwurf, dann öffnet sich der Ordner mit der Datei. |

| **E6 Eigenschaften Inventor** | ✅ **13.11.2026** (Version 0.11.0): **„Felder übertragen“** im Explorer (Befehlsleiste und Reiter „PDM-Felder“) für die markierten Dokumente: Der Server liefert je Dokument die PDM-Werte, die von der Datei abweichen, mit iProperty-Ziel (Übertragungsplan); der Explorer zeigt vorher genau, was in welche Datei geschrieben wird. Geschrieben wird **auf dem Arbeitsplatz in die Datei im Auftragsordner** per Apprentice (`PropertySets.FlushToFile`, ohne Versionsmigration, löst kein iLogic aus), danach wird sie als neue Version eingecheckt (Kommentar „PDM-Felder übertragen: …“). **Abweichung vom Plan (Weg A „Server-Auftrag“):** Ein Auftrag im Hintergrund hätte nur die Tresor-Kopie geändert und die Datei im Auftragsordner alt gelassen – beim nächsten Speichern wären die Werte wieder weg. So bleiben Auftragsordner und Tresor gleich. **Schutz:** nur in Arbeit und nicht von anderen ausgecheckt, nur Inventor-Dateien; die lokale Datei muss genau dem PDM-Stand entsprechen (sonst „nicht eingecheckte Änderungen – zuerst einchecken“); exklusiv geöffnete Dateien werden ausgelassen. **Index, Freigabedatum und Freigegeben von werden nicht übertragen:** Sie entstehen erst bei der Freigabe, und Freigegebenes ist schreibgeschützt; im PDF stehen sie über den Stempel (E4). **Abnahme** (Praxistest an Kopien von 25031, Originale unverändert): Projektbezeichnung im PDM geändert → neue Versionen von `.iam` und `.idw` mit dem neuen Wert in `BENENNUNG2` und Projektnummer in `Project`, Abgleich überall „stimmt“; das neu abgeleitete PDF zeigt die neue Bezeichnung im Schriftkopf. **Index im Schriftkopf (Entscheidung 14, Version 0.12.0):** „Zur Prüfung“ schreibt vorher den kommenden Index und alle abweichenden Felder in die Dateien und checkt sie neu ein; im Abgleich gilt in Arbeit kein Index, in Prüfung der kommende, danach der freigegebene. Praxistest an Kopien: nach „Neuer Index“ und „Zur Prüfung“ steht `002` in `.iam` und `.idw`, das neu abgeleitete PDF zeigt Index 002 im Schriftkopf. Schlägt das Schreiben fehl (Datei geöffnet, lokale Änderungen), fragt der Explorer, ob trotzdem zur Prüfung gegeben werden soll. **Offen:** HiCAD-Felder folgen mit dem Add-in (E7). |

| **E12 Workflow-Aufgaben, ToDo, Rollen** | ✅ **14.11.2026** (Version 0.13.0): **Rollen** Konstrukteur (einchecken, auschecken, Felder, zur Prüfung, neuer Index, verknüpfen, Artikel und Projekte pflegen), Prüfer (freigeben, zurückweisen, ungültig), Admin (alles, Benutzer verwalten); lesen darf jeder, gesperrte Benutzer dürfen nichts ändern. Geprüft wird im Server (403 mit Klartext „… braucht die Rolle Prüfer“), der Explorer graut nicht erlaubte Aktionen aus. **Benutzer** entstehen bei der ersten Anmeldung (Windows); **solange es keinen Admin gibt, wird der erste angemeldete Benutzer Admin mit allen Rollen** – nach dem Update ist das auf dem CAD-Rechner der, der den Explorer bzw. Worker zuerst startet; neue Kollegen sind Konstrukteur (einstellbar `Pdm:Roles:NewUserRoles`). Der letzte aktive Admin kann sich nicht entmachten. **Aufgaben:** „Zur Prüfung“ (mit Dialog: Prüfer wählen oder alle Prüfer, Kommentar) erzeugt eine Prüfaufgabe; Freigeben bzw. Zurückweisen erledigt sie; Zurückweisen (Begründung Pflicht) gibt dem Einreicher eine Aufgabe „Überarbeiten“, die mit dem nächsten „Zur Prüfung“ erledigt ist; von Hand erledigen möglich. **Explorer:** Benutzer und Rollen in der Kopfzeile, ToDo mit Zähler (prüft jede Minute und meldet neue Aufgaben), Reiter „Projekte | ToDo“ – eine Aufgabe zeigt ihre Dokumente in der Liste; Fenster „Benutzer und Rollen“ für den Admin. **Abnahme** (Test): „Zur Prüfung“ erzeugt eine Aufgabe beim Prüfer, ein Konstrukteur ohne Prüferrolle bekommt beim Freigeben „braucht die Rolle Prüfer“. Praxistest an Kopien im Explorer: Zur Prüfung mit Kommentar → ToDo (1) → Zurückweisen mit Begründung → Aufgabe „Überarbeiten“; Kollege als Konstrukteur angelegt. **Offen:** Benachrichtigung per E-Mail (braucht einen Mailserver), Rechte je Objekttyp (heute für alle Dokumentarten gleich). |

| **E11 Klassen, Masken, Ansichten, Mappen** | ✅ **14.11.2026** (Version 0.14.0): **Klassen** (Dokument bzw. Artikel) mit eigenen Feldern – Text, Zahl, Auswahl, Pflicht, optional iProperty-Ziel – als Felddefinitionen der Klasse; **Maske je Klasse** = Reiter „PDM-Felder“ mit den allgemeinen Feldern plus den Klassenfeldern, Spalte „Vorgabe“ (Klasse, Zahl/Auswahl, Pflicht), Werte werden geprüft („muss eine Zahl sein“, „erlaubt sind …“). **Automatische Einordnung** beim Einchecken über eine Regel (`SubType=SheetMetal`, `Kind=Drawing`, `Ext=.pdf`); Klasse von Hand im Reiter änderbar; Klassen pflegt der Admin. **Vorbelegt:** Klasse „Blechteil“ (Material → `WERKSTOFF`, Dicke (mm) → `DICKE`, Oberfläche als Auswahl → `OBERFLAECHE`; automatisch für Inventor-Blechteile). **Ansichten:** Suchtext, Status, Art, Klasse, „nur ausgecheckte“, Projekt und ausgeblendete Spalten als Ansicht speichern, persönlich oder für alle (Admin); mit Projekt ist es die gespeicherte Suche am Projekt; vorbelegt „Offene Freigaben“ und „Ausgecheckt“. **Mappen:** freie Sammlungen quer zu den Projekten (Reiter „Mappen“, „Zur Mappe“ in der Befehlsleiste, entfernen, löschen – Dokumente bleiben). **Abnahme:** Test und Praxistest an Kopien: 6 Blechteile aus 25005 und 25031 automatisch „Blechteil“ mit Material, Dicke, Oberfläche in der Maske; Ansicht „Offene Freigaben“ zeigt genau die Dokumente in Prüfung; Mappe „Wiederholteile“ angelegt und gefüllt. **Offen:** Felder für Artikelklassen (heute nur Einordnung), Klassen-Editor im Explorer (heute per API/Admin), Masken mit freiem Layout. |

| **E13 Arbeitsbereich, Hinweise, Vorlagen** | ✅ **14.11.2026** (Version 0.15.0): **Hinweise (⚠)** in der Dokumentliste und im Detailkopf, vom Server für die ganze Trefferliste berechnet: Zeichnung zeigt einen alten Modellstand, Ableitungen veraltet, gepflegtes PDM-Feld (Projekt/von Hand) weicht von der Datei ab (PDM-Werte wie Konstrukteur zählen nicht, sonst trüge fast alles ein ⚠). **Arbeitsbereich** (Fenster zum Auftragsordner des Projekts): je Datei aktuell / lokal geändert / veraltet (PDM hat eine neuere Version) / nicht im PDM / fehlt lokal – gleicher Inhalt per SHA-256 (Hash nur bei gleicher Größe), sonst entscheidet der Zeitpunkt; ohne „OldVersions“, „Veraltet“, Office-Sperrdateien und Ableitungskopien; neue und geänderte Dateien direkt einchecken. **Vormerken:** persönliche Mappe „Merkliste“ (Reiter „Mappen“). **Neu aus Vorlage:** Vorlagen aus `ProgramData\PDM W+E\Vorlagen`, `C:\HiCAD\HeliosMusterdateien` und den Inventor-Vorlagen; Name = nächste Nummer des Projekts (`25031_01`), Datei im Auftragsordner, sofort eingecheckt, auf Wunsch geöffnet. **Abnahme** (Test und Praxistest an Kopien): eine geänderte, nicht eingecheckte Datei (`Blech_1000.ipt`) wird als „lokal geändert“ gelistet; ⚠ an `25031.idw` mit „Zeichnung zeigt einen alten Modellstand“, nachdem die Baugruppe neu eingecheckt wurde; `25031_01.txt` aus Vorlage angelegt und eingecheckt. **Offen:** „Veraltete“ lokale Dateien auf Knopfdruck aktualisieren (heute über „Herunterladen“), Hinweise an Strukturknoten. |
| **E7 HiCAD-Plugin, Blattfelder** | ✅ **14.11.2026** (Version 0.16.0, Spike S1 siehe `src/HiCad.PdmSpike/README.md`).<br>**Plankopf:** Der aktuelle Wagner-Plankopf (z. B. BV TAXI NAGEL; 26001 und 25029 tragen noch das alte Schriftfeld) wird aus **Szenenattributen** über die Standard-Map `C:\HiCAD\sys\SchrFe_ausAttr.dat` gefüllt. HiCAD-Ziele der Standardfelder: Projektnummer → `Szene:_SZNATTRS05`, Kunde → `Szene:_SZNATTRS29` (Auftraggeber), Index → `Szene:_SZNATTRS35`, neu **Planinhalt je Blatt** → `Blatt:_SZNATTRS04`.<br>**Blattfelder:** Werte je Blatt („planinhalt@2“), sonst gilt der Dokumentwert für alle Blätter. Im Explorer erscheinen sie als „Planinhalt · Blatt 2“ im Reiter „PDM-Felder“; der Reiter „Blätter“ zeigt nun auch HiCAD-Szenen.<br>**Plugin** `src/Pdm.HiCad` (.NET Framework 4.8, eigener Ordner `exe\Plugins\PdmWE`, Abhängigkeiten über einen eigenen Resolver, da HiCAD ältere Fassungen von System.Memory/Unsafe mitbringt). Fenster „PDM W+E“ mit Stand im PDM und Feldern PDM gegen Szene. Knöpfe:<br>• **Felder übernehmen:** Szenen- und Blattattribute setzen, Plankopf jedes Blatts mit `TitleBlock.Fillout` neu ausfüllen.<br>• **Speichern und einchecken:** neue Version mit Szenenattributen und Blättern.<br>• **Zur Prüfung:** kommender Index in den Plankopf, speichern, einchecken, Status (Entscheidung 14).<br>Der Explorer lässt HiCAD-Szenen bei „Felder übertragen“ aus und verweist auf das Plugin. Das Setup installiert das Plugin, wenn HiCAD vorhanden ist und nicht läuft.<br>**Abnahme** (Praxistest an einer Kopie von BV TAXI NAGEL gegen den Entwicklungsserver; Originale per Prüfsumme unverändert): Einchecken → D000001 V1; Planinhalt Blatt 2 im PDM geändert → „Felder übernehmen“ → Plankopf zeigt den neuen Text; „Speichern und einchecken“ → **V2**, alle Felder ✓. „Zur Prüfung“ → V3, In Prüfung, Index `001` in der Datei.<br>**Befund:** HiCAD füllt den Plankopf beim Speichern erneut aus den Szenenattributen. Das Plugin lässt deshalb die Werte des aktiven Blatts in der Szene stehen; nach dem Speichern bleibt der neue Text (V4 geprüft).<br>**Offen:** ~~unterschiedliche Planinhalte auf mehreren Blättern überleben das Speichern nur auf dem aktiven Blatt~~ (widerlegt, siehe E7h); Indextabelle → E7d; referenzierte Teile (KRA) und Teileattribute („Teil:“) beim Einchecken. |
| **E7b HiCAD-Ableitungen** | ✅ **14.11.2026** (Version 0.17.0). **Weg:** HiCAD hat keinen Hintergrundbetrieb, und ein zweiter HiCAD-Start beendet sich sofort (nur eine Instanz). Deshalb erzeugt das **Plugin** die Ableitungen in der laufenden Sitzung: Knopf „Ableitungen erzeugen“ mit Zähler der wartenden Aufträge. Je Auftrag: Dateien „wie gespeichert“ aus dem Tresor, Szene **schreibgeschützt in einem eigenen Szenen-Slot** laden, exportieren, Slot schließen, zurück zur Zeichnung des Anwenders.<br>**Formate:** HiCAD-Szene = PDF + DWG + STEP (manuell und automatisch bei Freigabe). DWG je Blatt (`FileIO.Save` mit `DXFDWGSettings.DrawingSheet`), mehrere Blätter als ZIP im PDM und einzeln im Auftragsordner. STEP der ganzen Szene. **PDF:** DWG je Blatt → AutoCAD-Kernkonsole (`accoreconsole.exe`, AutoCAD 2026 vorhanden) → je Blatt eine Seite → zusammengeführt → Stempel bzw. ENTWURF wie bei Inventor. Das Papier (ISO A4–A0, quer/hoch) wird aus der Zeichnungsgröße geteilt durch den Blattmaßstab gewählt (`Scene.Scale` des Blatts; HiCAD exportiert ein A3-Blatt bei 1:2 als 840 × 594), schwarz-weiß (`monochrome.ctb`, umstellbar über `PDM_PLOT_STYLE`).<br>**Server:** Aufträge werden nach CAD-System vergeben (`ClaimRequest.CadSystems`, ohne Angabe nur Inventor): Der Worker holt nur Inventor-Aufträge, das Plugin nur HiCAD-Aufträge. Gemeinsame Teile (Stempel, Zusammenführen, Kopie in den Auftragsordner, ZIP) in `src/Pdm.Derivatives` (net48 + net8).<br>**Abnahme** (Praxistest an Kopien gegen den Entwicklungsserver): BV TAXI NAGEL freigegeben → 3 Aufträge → im Plugin erzeugt: `TAXI_NAGEL_rev.001.pdf` (2 Seiten A0 quer, Stempel „Index 001 · freigegeben …“, kein ENTWURF), `TAXI_NAGEL_rev.001_Blatt1/2.dwg` und `.stp`, alles im Auftragsordner. 26001 (5 Blätter A3 bei 1:2) → 5 Seiten A3 quer. Die eigene Szene war danach wieder aktiv; Originale per Prüfsumme unverändert.<br>**Befunde:** HiCAD fragt bei jedem Blattexport mit einer modalen Warnung („Ansichten … gegenüber dem Hauptmaßstab skaliert … Meldung zukünftig abschalten?“). Für die Ableitungen sollte sie einmal mit „Ja“ abgeschaltet werden, sonst muss jedes Blatt bestätigt werden. STEP großer Hallen ist sehr groß (TAXI NAGEL 600 MB).<br>**Offen:** DXF-Abwicklungen von Blechteilen aus HiCAD; Farbdruck als Option je Projekt. Ableitungen ohne Klick → E7c. |
| **E7c Ableitungen ohne Klick** | ✅ **14.11.2026** (Version 0.18.0). Das Plugin prüft alle 15 s (nur wenn die HiCAD-Oberfläche nichts zu tun hat), ob der Anwender **5 Minuten lang nichts eingegeben** hat (`GetLastInputInfo`, systemweit) und kein modaler HiCAD-Dialog offen ist (Hauptfenster gesperrt); höchstens einmal je Minute fragt es den Server nach wartenden HiCAD-Aufträgen und arbeitet sie ab. Kommt wieder eine Eingabe, endet die Runde nach dem laufenden Auftrag, der Rest folgt in der nächsten Pause. Einstellung `client.json` → `"HiCadAutoDeriveMinutes"` (Standard 5, `0` = nur Knopf; für Tests `PDM_HICAD_AUTO_IDLE_SECONDS`). Entscheidungslogik testbar in `Pdm.Derivatives/AutoDerivePolicy`.<br>**Befunde aus dem Praxistest:** (1) Ohne jede Eingabe kehrt `context.Load` (und der Blattexport) nicht zurück, wenn in HiCAD **keine Szene offen** ist: HiCAD steht dann in „Funktion/Objekt auswählen“ und wartet auf eine Taste (per ClrMD-Stack belegt: hängt in `SceneManager.load_scene`). Mausbewegung, Aktivieren des Fensters und WM_NULL helfen nicht, ein **Esc an das Fenster mit dem HiCAD-Tastaturfokus** schon. Ein Wächter schickt deshalb während des Exports Esc (PostMessage, zählt nicht als Eingabe), wenn HiCAD 4 s fast keine CPU braucht und kein Dialog offen ist. Mit offener Szene des Anwenders trat das Hängen nicht auf. (2) Die Warnung „Ansichten … skaliert“ würde die Automatik je Blatt anhalten; während des Exports sind daher die HiCAD-Meldungsfenster aus (`Configuration.DeactivateMessages`). Ergebnis pixelgleich mit dem von Hand bestätigten Export (alle 5 Blätter 26001); ein Lauf, bei dem nach der Warnung Esc kam, wich ab (dünnere Mittellinien) – dieser Fall entfällt jetzt.<br>**Abnahme:** 26001-Kopie, je Lauf STEP + DWG bzw. PDF + DWG, ohne Eingabe vollständig erzeugt (ohne offene Szene 7 bzw. 2 Esc des Wächters; mit offener Szene des Anwenders in Sekunden, ohne Esc). Danach war die Szene des Anwenders wieder aktiv und per Prüfsumme unverändert. |
| **E7d Indextabelle** | ✅ **14.11.2026** (Version 0.19.0, API-Stufe 13). **Inhalt:** Der W+E-Plankopf hat drei Indexzeilen über der Kopfzeile (A unten `_SZNATTRS37..40`, B `41..44`, C `45..48`; je Index, Datum, Änderung, Bearbeiter). Darin stehen die letzten drei Indizes, der älteste unten; bei mehr Indizes fällt der älteste heraus, freie Zeilen werden geleert.<br>**Herkunft:** Index aus der Freigabe; **Datum und Name des Eincheckens bei „Zur Prüfung“** (die Datei wird bei der Freigabe nicht mehr geändert, Entscheidung 14 – so bleibt die Tabelle über die Freigabe hinweg gleich); **Änderungstext** neu je Version (`DocumentVersion.ChangeNote`, Migration `RevisionChangeNote`), abgefragt im Plugin-Dialog „Zur Prüfung“ und mit dem Statuswechsel gespeichert (`LifecycleRequest.ChangeNote`). Ohne Text beim ersten Index: „Erstausgabe“. Der Text eines schon freigegebenen Stands wird nie überschrieben.<br>**Weg:** Der Server liefert die Tabelle als Teil des HiCAD-Übertragungsplans (Schlüssel `indextabelle.A.1` …, `RevisionTable` in den Contracts); vor „Zur Pruefung“ mit dem kommenden Index und dem Text (`TransferRequest.ChangeNote`), in Prüfung mit dem eingereichten Index. Das Plugin schreibt sie mit den übrigen Feldern und füllt den Plankopf neu; im Panel erscheint je belegter Zeile eine Zeile „Indextabelle A/B/C“ mit Abgleich.<br>**Abnahme** (Kopie von BV TAXI NAGEL, frische Testdatenbank): Einchecken → V1; „Zur Prüfung“ ohne Text → Zeile A „001 · 14.11.2026 · Erstausgabe · mwagn“ im Plankopf; Freigabe, Neuer Index, „Zur Prüfung“ mit „Test: Index 002“ → Zeile B darüber; PDM-Version 3 trägt die Attribute und den Text; Panel in Prüfung und nach Freigabe ✓. Original per Prüfsumme unverändert.<br>**Nachtrag 0.20.0:** Der Explorer fragt den Änderungstext bei „Zur Prüfung“ ebenfalls ab (Feld „Änderung“ im Statusdialog, für alle Dokumente) und zeigt ihn im Reiter „Versionen“. Inventor: Stichprobe der Zeichnungen 2022–2026 (Apprentice, an Kopien) – die heutigen Vorlagen tragen nur `CAK_INDEX`, keine `AENDR3–7`; eine Inventor-Indextabelle entfällt daher, bis eine Vorlage sie bekommt. Praxistest: D000001 im Explorer mit „Explorer-Test: Aenderungstext“ zur Prüfung gegeben → Text an Version 3, im Reiter „Versionen“ sichtbar. |
| **E7e Szenenteile als Artikel** | ✅ **14.11.2026** (Version 0.21.0, API-Stufe 14, Entscheidung 15). **Weg:** Beim Einchecken liest das Plugin den Teilebaum der Szene: stücklistenrelevante Knoten mit Positionsnummer, je Position zusammengefasst (Menge = Vorkommen in der ganzen Szene); Positionen 0 und nicht stücklistenrelevante Teile (z. B. Kugellager ohne Position) bleiben draußen. Benennung aus `$BB`, Werkstoff aus `$07` (Stahlbau: S235JR …; der Katalogwerkstoff am Teil ist nur eine Katalog-ID). Normteile → Bibliotheksartikel (Schlüssel = Normbezeichnung, über alle Aufträge gemeinsam); Baugruppen und Teile → `ScenePart` in der Struktur.<br>**Server:** je Szene und Position ein Artikel (`Article.ScenePosition`, Hauptdokument = Szene, gefilterte eindeutige Indizes; Migration `ArticleScenePart`), Sachnummer „Auftrag-Position“ (`SceneParts.PartNumber`), Werkstoff (`Article.Material`) bei jeder neuen Version aus dem CAD, Benennung nur beim Anlegen. Status, Index und Freigabe folgen der Szene (`FollowDocuments` jetzt für alle Hauptdokumente). Stückliste mit Spalte „Werkstoff“ (auch im CSV); der Explorer zeigt „Struktur“ und „Stückliste“ jetzt auch für HiCAD-Szenen.<br>**Abnahme** (Kopien, frische Testdatenbanken): 26001 → 8 Positionen (Lagerbock-Baugruppe, 4 Teile 26096-1000…1003, 3 Normteile je 4 Stück; ohne Werkstoff, wie im Modell). BV TAXI NAGEL → 150 Positionen (25 Baugruppen, 115 Teile alle mit Werkstoff, 10 Normteile), z. B. „26095-113 C180-40 S390GD+Z275“. Originale per Prüfsumme unverändert.<br>**Grenzen (Stufe 1):** Die Stückliste der Szene ist flach (Baugruppen und ihre Teile stehen nebeneinander, Mengen über die ganze Szene); verschachtelte Strukturen und referenzierte Teile (`.KRA`) folgen, wenn es sie in der Praxis gibt. |
| **E7f DXF-Abwicklungen aus HiCAD** | ✅ **14.11.2026** (Version 0.22.0). **Weg:** `FileIO.Save(Verzeichnis, new DXFSheetDevelopment3DSettings(null, Complete, false))` wickelt alle Bleche der Szene ab – HiCAD-Blechteile **und Stahlbaubleche** (Brennteile, Knotentyp `SteelPlate`) – und meldet je Datei Position, Stückzahl, Werkstoff, Dicke und Maße (`DXFSheetDescription`). Das Plugin benennt die Dateien „Ziel_Pos107.dxf“ (HiCAD meldet dieselbe Datei je Vorkommen erneut – doppelte werden übersprungen), mehrere als ZIP im PDM, einzeln im Auftragsordner; der Hinweis des Auftrags listet je Position „Bl 20, 12 Stk., 20 mm S235JR“.<br>**Server:** Das Plugin zählt beim Einchecken die Bleche (`PDM:SheetMetalCount`); HiCAD-Szenen mit Blechen bekommen DXF als Standardformat (auch bei Freigabe), ohne Bleche wird DXF abgelehnt („nur für Szenen mit Blechteilen“).<br>**Abnahme** (Kopien, frische Testdatenbank): BV TAXI NAGEL (704 Stahlbaubleche, 20 Blechteile) → DXF-Auftrag im Plugin in rund einer Minute, ZIP mit den Abwicklungen je Position; Stichprobe geplottet: Pos. 107 (Bl 20, 807 × 200 mm, 8 Bohrungen mit Mittelpunktmarken) und Pos. 5000 (Blechteil 4 mm mit Biegelinien) richtig. 25030 (zwei Translationsteile) und die Kanal-Anfrage (leer) haben keine Bleche → kein DXF. Originale per Prüfsumme unverändert. |
| **E7g Mehrstufige HiCAD-Stückliste** | ✅ **14.11.2026** (Version 0.23.0, API-Stufe 15). **Lesen:** Beim Gang durch den Teilebaum merkt sich das Plugin die nächste übergeordnete Baugruppe mit Positionsnummer (`Within`); Baugruppen ohne Position wirken wie Phantome (ihre Teile hängen eine Ebene höher). Je (Baugruppe, Position) zusammengefasst; die Menge gilt je **eine** Baugruppe (Vorkommen geteilt durch die Anzahl dieser Baugruppen in der Szene, denn in HiCAD ist jede eingebaute Baugruppe ein eigener Knoten). Normteile genauso. **Speichern:** `structure_items.Within` (Migration `StructureWithin`); nur für Szenen- und Normteile einer HiCAD-Szene erlaubt. Je Position bleibt es **ein** Artikel, auch wenn sie in mehreren Baugruppen steckt. **Anzeige:** Strukturbaum mit Ebenen; strukturierte Stückliste eingerückt (`BomRow.Level`), Menge je Baugruppe; Teileliste löst Szenen-Baugruppen auf und multipliziert; CSV mit Spalte „Ebene“. **Praxistest** (Kopie BV TAXI NAGEL): 190 Positionen, 145 in 24 Baugruppen, strukturiert 205 Zeilen auf 4 Ebenen, Teileliste 126 Artikel. |
| **E7h Planinhalt je Blatt (Nachweis)** | ✅ **14.11.2026** (Version 0.23.0, ohne Codeänderung). Die Vermutung aus E7, HiCAD fülle beim Speichern alle Planköpfe aus den Szenenattributen neu, ist **widerlegt**. **Versuch** an Kopien von BV TAXI NAGEL (2 Blätter), je Blatt eigener Planinhalt über `TitleBlock.Fillout` je Blatt, danach jedes Blatt als DXF exportiert und nach dem Text gesucht: Speichern per API, Speichern über die Oberfläche, Speichern nach Wechsel des aktiven Blatts und Neuladen in einem eigenen Slot – jedes Blatt behält seinen Text. Die HiCAD-Map `SchrFe_ausAttr.dat` bleibt unverändert (Prüfsumme). **Abnahme** gegen den Entwicklungsserver: `planinhalt@1` = „Ansichten und Schnitte Halle“, `planinhalt@2` = „Grundriss und Details Fassade“ im PDM → „Felder übernehmen“ (beide ✓) → „Speichern und einchecken“ → V2, beide Felder synchron → PDF-Ableitung mit 2 Seiten: Seite 1 trägt nur den Text von Blatt 1, Seite 2 nur den von Blatt 2. **Hinweis:** Beim Export von großen Blättern wartet HiCAD gelegentlich ohne Eingabe; der Wächter aus E7c (Esc) löst das. |
| **Probelauf 1 (Echtbetrieb)** | ✅ **14.11.2026** (Version 0.24.0). Installiertes System 0.23.0 (PostgreSQL, OneDrive-Auftragsordner, Kopie in den Auftragsordner an), Testauftrag `26099 - PDM Probelauf` mit einer Kopie von BV TAXI NAGEL (Original per Prüfsumme unverändert). Ablauf: Einchecken (D000002, 190 Positionen, 140 Szenenartikel, mehrstufige Stückliste im Explorer eingerückt) → Projekt 26099 im Explorer → Planinhalt je Blatt und Benennung gepflegt → Plugin „Felder übernehmen“ (4 Werte, 2 Blätter) → V2 → „Zur Prüfung“ (V3, Index 001, Indextabelle „001 · 14.11.2026 · Erstausgabe · mwagn“) → Freigabe im Explorer → 4 Aufträge → „Ableitungen erzeugen“ (4 min): PDF (2 Seiten), DWG (2 Blätter), STEP fertig und im Auftragsordner, **DXF HTTP 500**. **Befunde und Behebung:** (1) `jobs.Message` hat 4000 Zeichen, der DXF-Hinweis war länger (SQLite prüft Längen nicht) → Server kürzt beim Abschluss wie schon beim Fehler. (2) HiCAD schreibt je Blech-**Instanz** eine DXF (115 Dateien, 41 Positionen; die Dateien einer Position unterscheiden sich nur in der Lage) → `FlatPatterns.Select`: je Position eine DXF, abweichendes Maß bleibt als `_2` mit Hinweis. (3) Kopien im Hinweis ab 4 Dateien als eine Zeile (`DerivativeFiles.Summarize`). (4) Dauerhaftes ⚠ an der Szene: „Inhalt / Benennung“ zielt auf `Teil:$BB`, Projektbezeichnung und Konstrukteur haben kein HiCAD-Ziel → nur Felder mit Szenen-/Blattziel (HiCAD) bzw. iProperty-Ziel (Inventor) werden abgeglichen. (5) Später angelegtes Projekt erreicht jetzt sofort auch die Szenenartikel. (6) Statustext „Übertragung folgt mit Etappe E6“ ersetzt. **Nachtrag 0.25.0** (nach Installation von 0.24.0, DXF-Lauf erfolgreich): (7) HiCAD meldet weitere Instanzen mit Position 0 und 0 Stück, die Position steht im Dateinamen (`0xBl 15_Pos--102.dxf`) → `FlatPatterns.PositionFromName`; TAXI NAGEL: 115 → 22 DXF (17 Positionen + 5 mit abweichendem Maß). (8) Im Auftragsordner bleibt eine alte Datei nur, wenn derselbe Name mit gleichem Inhalt wieder entsteht (sonst „Veraltet“). (9) **Logo fehlte in der PDF:** Das W+E-Logo ist ein Bitmap in der Szene; HiCAD lässt Bitmaps beim DWG-Export weg (die API kann sie auch nicht lesen). Lage und Größe an der von HiCAD gedruckten PDF `BV Taxi Nagel_Blatt_2_rev.3.pdf` vermessen (Breite 36,88 mm, linke Kante 125,43 mm vor dem rechten, Unterkante 22,11 mm über dem unteren Blattrand). Das Plotskript meldet, ob der W+E-Plankopf da ist (Text „Planinhalt/Bauabschnitt“, auch in Blöcken) und wie groß das Blatt ist; `PdfStamp.Logo` setzt `plankopf-logo.png` (neben `client.json` bzw. `PlotLogo`) mit PdfSharp. Ein AutoCAD-Bild (`-IMAGE`) wurde verworfen: in der HiCAD-Sitzung plottete die Kernkonsole einen Rahmen mit, unabhängig von `IMAGEFRAME`/`FRAME`. (10) **Maßstab:** Über die API füllt HiCAD `$MASSSTAB` aus dem Blattmaßstab (1:1), beim eigenen Ausfüllen stand 1:75; ein selbst gesetztes `$MASSSTAB` ignoriert HiCAD, eine Map ohne die Zeile leert das Feld. Lösung: Kopie der Map (`SchrFe_PDM.dat` im Plugin-Logordner), die `PDM_MASSSTAB` liest; das Plugin setzt es je Blatt auf den häufigsten Ansichtsmaßstab (BV TAXI NAGEL: beide Blätter 1:75). (11) Stempel auf gedrehten Seiten (/Rotate) aufrecht unten links. Praxistest an einer frischen Kopie gegen den Entwicklungsserver: Logo auf beiden Seiten ohne Rahmen, Maßstab 1:75, Planinhalte je Blatt. **Offen:** ~~Kopie in den Auftragsordner vor dem Abschluss des Auftrags~~ (0.27.0: erst nach dem Abschluss); ~~DWG-Ableitung ohne Logo~~ (0.30.0); mit 0.23/0.24 ausgefüllte Szenen tragen 1:1, bis „Felder übernehmen“ erneut läuft. |
| **E7i Vorschau für HiCAD-Szenen** | ✅ **15.11.2026** (Version 0.26.0). Das Plugin übergibt beim Einchecken ein Vorschaubild: `ISD.CAD.Data.SnapShot` der aktiven Szene (aktuelle Ansicht, `Create(512 x 512, keepAspect)`, Hintergrund weiß über `BackgroundOption.UserColor`), PNG. Der Windows-Vorschau-Handler von HiCAD (`.SZA`) bleibt ausgeschlossen: Für Szenen ohne eingebettetes Bild liefert er ein Werbebild. Praxistest (frische Kopie BV TAXI NAGEL, Entwicklungsserver): 512 × 313 Pixel, 11 KB, zeigt das aktive Blatt mit Ansichten und Plankopf. Bestehende Szenen bekommen die Vorschau beim nächsten Check-in. |
| **E14 Stückliste als Excel** | ✅ **15.11.2026** (Version 0.28.0). Explorer, Reiter „Stückliste“, „Als Excel …“ (`Pdm.Client.Windows.BomExcel`, ClosedXML). Eine W+E-Stücklistenvorlage gab es nicht; Kopf und Aufbau lehnen sich an `Zeichnungsliste_Vorlage.xlsx` an. Gefüllt wird nach Beschriftungen statt nach festen Zellen, damit eine eigene Vorlage ohne Programmänderung passt: Kopfwerte in die Zelle rechts neben „Auftrag Nr.:“, „Kunde:“, „Bezeichnung:“/„Anlage:“, „Dokument:“, „Version:“, „Datum:“, „Erstellt:“, „Art:“; Spalten über die Überschriftenzeile (erste Zeile mit „Pos.“) und Synonyme (Menge/Stk., Werkstoff/Material, Benennung/Bezeichnung …); unbekannte Spalten bleiben unangetastet. Vorlage: `06_ZeichnungenStueckliste_Vorlage.xlsx` im Auftragsordner, sonst `ProgramDataPDM W+EVorlagen`. Strukturiert: Benennung je Ebene eingerückt, Baugruppen fett; Teileliste: Mengen über alle Ebenen. Praxistest mit D000002 (BV TAXI NAGEL, 205 Zeilen) vom installierten Server, Ausdruck über Excel geprüft. |
| **Farb-PDF je Projekt** | ✅ **15.11.2026** (Version 0.29.0). Einstellung im Projekt (Attribut `PDM:PdfFarbig` = „ja“, Projektdialog „PDFs farbig“), keine Datenbankänderung. `JobWork.Color` aus dem Projekt des Dokuments. **HiCAD:** Plotstil „.“ (Farben wie gezeichnet); vorher setzt das Plotskript in der Arbeitskopie der DWG Gelb (AutoCAD-Farbe 2: Ansichtstitel, Maße, Texte) auf Farbe 7, wie HiCAD beim eigenen Druck – sonst wäre Gelb auf Weiß kaum lesbar (BV TAXI NAGEL Blatt 2: 583 Elemente). `PDM_PLOT_STYLE` überschreibt weiterhin. **Inventor:** PDF-Übersetzer mit `All_Color_AS_Black` = 0; ohne Farbe unverändert Inventors Vorgabe. Geprüft: Blatt 2 farbig gegen schwarz-weiß (0 farbige Punkte) und gegen den HiCAD-Druck. Inventor-Farbe nur über den Test der Auftragsdaten geprüft, nicht mit einer echten Zeichnung. |
| **Logo in der DWG** | ✅ **15.11.2026** (Version 0.30.0). Nach dem DWG-Export (je Blatt) hängt das Plugin über die AutoCAD-Kernkonsole das Logo als Bild in den W+E-Plankopf (`AutoCadPlot.AddLogoToDwg`: Plankopf-Text prüfen, `-IMAGE` anhängen, Lage und Größe per `entmod` wie in der PDF, Transparenz an, Bildverweis relativ `plankopf-logo.png`, `QSAVE`). Die PNG liegt neben den DWGs, kommt in die ZIP im PDM und in den Auftragsordner. **Befund:** `IMAGEFRAME` vor dem Einfügen gesetzt blieb in der DWG auf 1 (Rahmen wird gedruckt) – erst kurz vor dem Speichern gesetzt bleibt 2 (nur Bildschirm); damit erklärt sich auch der Rahmen aus dem ersten Logo-Versuch für die PDF. Praxistest (frische Kopie BV TAXI NAGEL, Entwicklungsserver): ZIP mit 2 Blatt-DWGs und der PNG, Blatt 1 aus dem entpackten Ordner geplottet: Logo da, Inhalt vollständig, Maßstab 1:75; Blatt 2 im Ordner mit der PNG: kein Rahmen. Die DWGs werden durch das Speichern in AutoCAD kleiner (Blatt 1: 41 → 23 MB). |
| **Sicherungstest** | ✅ **15.11.2026** (Version 0.31.0). Jüngste Sicherung `Sicherungen\vor-update\20261115-031807` (Dump 91 KB, Tresor 11 Inhalte, 859 MB). Eigener PostgreSQL-17-Cluster im Scratchpad (`initdb`, Port 5433, nur localhost, nur für den Test), leere Datenbank, dann `PdmServer.exe restore` über Umgebungsvariablen (Postgres auf 5433, Test-Tresor) – `server.json` und Datenbank des echten Systems wurden nicht benutzt. Ergebnis: 3 s, 11 Inhalte geprüft, 0 fehlen, 0 beschädigt. Testserver auf dem zurückgespielten Stand gegen das laufende System über die API verglichen: gleich (2 Dokumente, Projekt, Status/Index/Versionen, Datei-Prüfsummen, Stückliste 205 Zeilen, 5 Ableitungen, alle Felder); die Szene V3 kam Byte für Byte zurück. Danach Testserver, Cluster und Testdaten entfernt. **Befund:** keine tägliche Sicherung eingerichtet, nur die Sicherungen vor Updates auf demselben Laufwerk. **Behebung:** Das Setup bietet beim Update „Tägliche Sicherung – jetzt einrichten“ (Ziel, Uhrzeit) an, wenn der Server hier läuft und die Aufgabe `PDM W+E\Sicherung` fehlt (`ISystemActions.TaskExists`); eine vorhandene Aufgabe bleibt. Die Aufgabe läuft als SYSTEM – ein NAS-Ordner muss für das Computerkonto beschreibbar sein. |

**Befunde aus der Umsetzung:**
- **Update 0.5 → 0.6 brach ab, Server-Ordner halb gelöscht (11.11.2026):** Das Setup löschte den alten Programmordner direkt nach dem Anhalten des Dienstes; eine Datei (`clrjit.dll`) war noch belegt, der Ordner blieb mit 51 von 354 Dateien zurück. Daten waren nicht betroffen (Sicherung vor dem Update war angelegt). Seit 0.6.1 wird neu entpackt, dann per Umbenennen getauscht (scheitert das, bleibt der alte Ordner vollständig), das Setup wartet auf das Ende des Dienstprozesses und repariert eine halbe Installation mit der Sicherung desselben Tages. Test vorhanden.
- **Inventor-PDF enthielt bisher nur Blatt 1:** Inventors Standard für den PDF-Export ist „aktuelles Blatt“ (`Sheet_Range` = 14081). Auch die bisher von Hand erzeugte `25031_rev.001.pdf` hatte nur 1 Seite, obwohl die Zeichnung 2 Blätter hat. Der Worker exportiert alle Blätter (14082).
- **DWG aus Inventor:** Mit Inventors Standard-`exportdwg.ini` (`USE TRANSMITTAL=Yes`) entsteht keine einzelne DWG. Der Worker baut sich eine eigene Einstellung (ohne Transmittal, AutoCAD 2018, Papierbereich). Mehrere Blätter ergeben **eine DWG je Blatt** (`_Blatt_1.dwg` …): im PDM als eine ZIP-Datei, im Auftragsordner einzeln.
- **PDFsharp nur in Version 6.2.2:** Die über NuGet zuerst gezogene Version 6.5.0 bricht mit einer Lizenzprüfung ab („The loaded license is not valid“) und ist auf der Projektseite nicht als Release aufgeführt. Fest eingestellt ist die dokumentierte MIT-Version 6.2.2 (keine Kosten).
- **Eigene Inventor-Instanz:** Der Worker startet Inventor unsichtbar als eigenen Prozess (ca. 11 s), die Sitzung des Konstrukteurs bleibt unberührt. Nach 10 Minuten ohne Auftrag beendet er Inventor wieder.
- **Installationspaket ohne WiX:** WiX verlangt ab Version 6 von Firmen mit Umsatz eine Wartungsgebühr (Open Source Maintenance Fee), Version 5 wird nicht mehr gepflegt. Passend zu „keine weiteren Kosten“ ist das Setup ein eigenes .NET-Programm (`src/Pdm.Setup`): keine Lizenzfrage, kein Fremdwerkzeug, und die Logik für PostgreSQL, Sicherung und Umzug ist ohnehin eigener Code. Verzichtet wird auf MSI (Verteilung per Gruppenrichtlinie), das braucht ein kleiner Betrieb nicht.
- **ZIP unter Windows PowerShell 5.1:** `ZipFile.CreateFromDirectory` schreibt Pfade mit `\`. Der erste Probelauf entpackte deshalb 0 Dateien. Das Build-Skript schreibt die Einträge jetzt selbst, das Setup verträgt beide Schreibweisen (Test vorhanden).
- **Server als Programm gestartet:** Die Einstellungen werden immer neben der exe gesucht, nicht im aktuellen Ordner (Dienst und Aufgabenplanung starten in `System32`).
- **Apprentice und Zeichnungen:** Blätter, Blattgröße und Ansichten sind lesbar. Der Ansichtsmaßstab `ScaleString` ist in Apprentice nicht umgesetzt (`E_NOTIMPL`), `Scale` liefert ihn. Der Reader liest deshalb jeden Blattwert einzeln: Ein fehlender Wert bricht das Einlesen nicht mehr ab. Vorher fiel dadurch die ganze Datei auf „nicht lesbar“, und die Referenzen fehlten.
- **Inventor-Zeichnung referenziert direkt Baugruppe und Teile** (25031.idw → iam + 2 ipt). Die Freigaberegel gilt deshalb nur für das **Hauptmodell** einer Zeichnung, also ein Modell, das nicht schon über ein anderes Modell der Zeichnung enthalten ist (hier nur die iam). Ein Blech darf also vor der Baugruppenzeichnung freigegeben werden. Im Explorer steht am Blech „über Baugruppe enthalten“.
- **OneDrive:** Der Inventor-Vorschau-Handler liefert für Dateien in OneDrive-Ordnern kein Bild (0x8004B205). Aus einer temporären Kopie klappt es (≈ 130 ms). Ist so umgesetzt. .NET meldet das OneDrive-Attribut „Reparse Point“ nicht zuverlässig, deshalb greift der Ausweg anhand des Dateityps.
- **HiCAD:** Der HiCAD-Vorschau-Handler liefert für Szenen ohne eingebettetes Bild ein **HiCAD-Werbebild**. HiCAD-Dateien bekommen deshalb keine Windows-Vorschau. Die Vorschau kommt per `SnapShot` aus dem Plugin (noch offen).
- **Konstrukteur/Freigegeben von:** werden ohne Windows-Domäne geführt (`mwagn` statt `WAGNER\mwagn`), passend zum Inventor-iProperty `Designer`.
- **Echte Daten 25031:** `Project` (Projektnummer) ist in den Dateien leer, Kunde und Projektbezeichnung (`BENENNUNG1/2`) stimmen bereits mit dem Projekt überein. Die Übertragung (E6) füllt die Lücken.

\* Aufwand für eine Person mit dem bestehenden Code als Basis. Gesamt E1–E7 **ca. 13–17 Wochen**, mit E8–E13 (§8.4) und I1 (§9.5) **ca. 28–36 Wochen**. E1 und E2 sind unabhängig voneinander und können sofort starten. E4 ist die Voraussetzung für E5 und E6.

---

## 6. Risiken

| # | Risiko | Gegenmaßnahme |
|---|---|---|
| R1 | Inventor für Ableitungen unbeaufsichtigt auf einem Server: **Lizenzbedingungen** (Autodesk) | Start mit Worker auf dem CAD-Arbeitsplatz; Autodesk-Bedingungen bzw. Design Automation API prüfen |
| R2 | **HiCAD 2D-PDF** nicht als API-Export gefunden | S1: PDF über HiCAD-Druck/Plotmanager (PDF-Drucker), über `ExecuteTask`, oder DWG → PDF; mit ISD klären |
| R3 | HiCAD-Hintergrundbetrieb unbelegt | Bis zum Nachweis Weg B (Plugin im laufenden HiCAD) |
| R4 | iLogic/MuM-Multitool reagiert auf Speichern und kann PDM-Werte überschreiben | Regeln inventarisieren; Reihenfolge testen; Job schreibt per Apprentice (löst kein iLogic aus) |
| R5 | Große Baugruppen (bis 40 MB, viele Referenzen) beim STEP-Export | Zeitlimits, Fortschritt im Job, nur bei Freigabe automatisch |
| R6 | Umlauf-Vermerk ist nur so gut wie die Erfassung | Ausgabe automatisch beim Download/Versand aus dem PDM; manuelle Ausgaben einfach nachtragbar |

---

## 7. Entscheidungen

### Entschieden am 10.11.2026

| # | Frage | Entscheidung | Folge für die Umsetzung |
|---|---|---|---|
| 1 | **Index-Format** | **Numerisch `001`, `002`, …** wie heute in `CAK_INDEX` und in den PDF-Namen (`25031_rev.001.pdf`) | Die Freigabe vergibt `001` statt `A` (umgesetzt 10.11.2026, Buchstaben bleiben als Einstellung möglich). Schriftkopf und PDF-Namen bleiben wie gewohnt. |
| 4 | **Automatische Ableitungen bei Freigabe** | **Zeichnung → PDF**, **Zeichnung → DWG**, **Modell → STEP**, **Blechteil → DXF-Abwicklung** | Der Job-Server (E4) braucht vier Ausgabeformate. Die DXF-Abwicklung kommt neu dazu (Inventor-Abwicklung, für Laser-/Kantteile). Manuell ist jedes Format jederzeit möglich. |
| 5 | **Ablage** | **Im PDM und zusätzlich als Kopie im Auftragsordner** | Die Ableitung liegt im Tresor (mit Umlauf-Vermerk) und wird in den Auftragsordner geschrieben, dort wo ihr heute sucht. Standard: neben der Quelldatei wie `25031_rev.001.pdf`, der Zielordner ist einstellbar. Veraltete Kopien werden umbenannt bzw. verschoben, damit im Ordner nur der gültige Stand liegt. |
| 6 | **PDF-Stempel** | **Fußzeile + „ENTWURF“** | Fußzeile „PDM W+E · Nummer · Index · freigegeben am/von“. Nicht freigegebene Stände erhalten zusätzlich das Wasserzeichen „ENTWURF – nicht für die Fertigung“. |
| 11 | **Server-Rechner** | **Vorerst auf dem CAD-Rechner, später ein eigener Server** | Erste Installation mit „Alles auf diesem Rechner“ auf dem CAD-Rechner (PostgreSQL läuft dort bereits). Der Umzug auf einen eigenen Server wird von Anfang an mitgeplant (§9.6): Arbeitsplätze sprechen den Server über einen festen Namen an, Daten liegen getrennt von den Programmen, Umzug per Sicherung und Wiederherstellung. |
| 12 | **Code-Signatur** | **Vorerst ohne Signatur, keine zusätzlichen Kosten** | Das Setup wird unsigniert gebaut und im eigenen Netz verteilt. Windows zeigt beim Installieren „Unbekannter Herausgeber“, das wird einmal bestätigt. Der Build ist für eine spätere Signatur vorbereitet (ein Schalter, abgeschaltet). Wege und Kosten für später: §9.4. |
| 9 | **Artikelnummer** | **Eigener Nummernkreis** (12.11.2026) | Das PDM vergibt `A000001` … fortlaufend. Die heutige Sachnummer bzw. Inventor-`Part Number` bleibt als Feld am Artikel erhalten und wird angezeigt. |
| 10 | **Normteile** | **Eigene Artikel** (12.11.2026) | Jedes Normteil wird einmal als Artikel (Teiletyp „Normteil“, mit Normbezeichnung) geführt und über alle Aufträge wiederverwendet. Normteile liegen in der Inventor-Bibliothek und werden nicht eingecheckt: Sie entstehen mit der Stückliste (E9). **Befund E9:** In den Aufträgen liegen auch Kopien von Normteilen (`03_Normteile`, teils `02_Bauteile`); sie werden eingecheckt, hängen aber am selben Bibliotheksartikel. |
| 7 | **Empfänger im Umlauf-Vermerk** | **Vorschlagsliste plus frei** (13.11.2026) | Auswahl aus Fertigung, Kunde, Lieferant, Prüfer, Intern; zusätzlich frei eintippbar (z. B. ein bestimmter Lieferant). Frei eingegebene Empfänger erscheinen später als Vorschlag. Die **Zeichnungsliste** füllt eure Excel-Vorlage `Zeichnungsliste_Vorlage.xlsx`. |
| 14 | **Index im Schriftkopf** | **Bei „Zur Prüfung“** (13.11.2026) | Der Explorer schreibt beim „Zur Prüfung“ den kommenden Index (`CAK_INDEX`) zusammen mit allen abweichenden PDM-Feldern in die Dateien im Auftragsordner und checkt sie neu ein; der Prüfer sieht im Schriftkopf schon den richtigen Index, bei der Freigabe ändert sich die Datei nicht mehr. Freigabedatum und „freigegeben von“ stehen nur im PDF-Stempel (nicht in der Datei, nicht im Abgleich). |
| 15 | **Sachnummer von HiCAD-Szenenteilen** | **Auftrag-Position** (14.11.2026) | HiCAD-Teile haben heute keine Sachnummer im Modell, nur Positionsnummern je Auftrag. Jedes eigene Teil (Position) einer Szene wird ein PDM-Artikel (A00000x) mit Sachnummer „Auftrag-Position“ (z. B. 26001-1002); Status und Index folgen der Szene. In die HiCAD-Teile wird nichts geschrieben. Normteile bleiben gemeinsame Bibliotheksartikel (Entscheidung 10). |

### Noch offen (blockieren E4 nicht)

2. **Woher kommen Projekte?** Im PDM anlegen (so umgesetzt), oder später aus eurem **ERP** übernehmen (läuft auf derselben PostgreSQL)?
3. **Fest definierte Felder:** Ist die Vorschlagstabelle in §3.5 richtig? Welche weiteren Felder (Werkstoff, Oberfläche, Toleranzklasse …)?
8. **Worker-Standort:** Annahme bis auf Weiteres: **auf dem CAD-Rechner** (sofort, ohne Zusatzlizenz).
13. **Fester Servername:** Lässt sich im Netz (Router bzw. DNS) ein Name wie `pdm-server` anlegen, der vorerst auf den CAD-Rechner zeigt? Sonst trägt das Setup den Rechnernamen ein, und beim Umzug wird er an jedem Arbeitsplatz einmal geändert (§9.6).

---

## 8. Abgleich mit HELiOS Desktop

Grundlage sind zwei Bildschirmfotos von HELiOS Desktop 2026 (Projekt „Modellstruktur“, Beispieldaten von ISD, Stand 30.10.2025): das Hauptfenster und das Dokumentfenster von `DN-000001` mit Modellstruktur. Ziel ist, den **Aufbau** zu verstehen. Übernommen wird nicht das Aussehen, sondern was sich davon bewährt hat.

### 8.1 Aufbau von HELiOS (was die Bilder zeigen)

**Hauptfenster**

| Bereich | Inhalt |
|---|---|
| **Menüband** | Suche · Eingabe · Extras (Benutzer wechseln, **Arbeitsbereich anzeigen**, **Jobübersicht** = „HELiOS Spooler“, Optionen) · Admin-Tools. Die Titelleiste zeigt Projekt, Mappe, Benutzer und **Gruppe** („PDM-Administratoren“) |
| **Explorer links** (Reiter) | **Projektexplorer** · **Mappenexplorer** · **Produktexplorer** · **Artikelklassenexplorer** · **Dokumentklassenexplorer** · **ToDo**. Im Projektbaum hängen unter einem Projekt nicht nur Daten, sondern auch **Konvertierungsoptionen** (Einstellungen für Ableitungen) und gespeicherte Abfragen wie **Volltextsuche** |
| **Links unten** | Eigenschaften · Grafik (Vorschau des gewählten Objekts) |
| **Mitte oben: Artikel** | Artikelnummer (`SN-000001` …), Index, Status (Ampel), Workflow-Symbol, Benennung, **Teiletyp** (Product, Assembly, Part, Others), Bezeichnung, **Normbezeichnung**, Erstelldatum, Ersteller. Reiter „Artikel / Dokumente (**Kombi**)“. **Ansicht** „Standard“ mit Filter |
| **Mitte unten: Dokumente** | Dokumentnummer (`DN-000001` …), Hinweissymbol ⚠, Index, Status, Workflow, Benennung (Entwurf, 3D-Modell, Montagezeichnung, Fertigungszeichnung), **Dokumenttyp** (HiCAD Drawing, HiCAD Part/Variant), Erstelldatum, Ersteller, Datei geändert am, Gesperrt von |
| **Rechts oben: Detail** | Kopf „DN-000001 (Dokument), **Projektkontext**: Modellstruktur“. Reiter **Maske** · **Erweiterte Maske** · **Grafik** (Unterreiter Konstruktion / Ansicht, mit Drucken). Unter dem Bild steht die Beziehung: „DN-000001 (**Ziel über ‚Bauteil-Konstruktion‘**); SN-000001“ |
| **Rechts unten: Beziehungen** | **Ziele** · **Quellen** · **Modellstruktur** · **Blattstruktur** · **Verwendete Artikel** |

**Dokumentfenster** (eigenes Fenster je Objekt)

| Bereich | Inhalt |
|---|---|
| **Menüband „Allgemein“** | Stammdaten bearbeiten · **Vormerken** (Merkliste) · **Öffnen zum Bearbeiten** · Replikation anfordern (mehrere Standorte) · **Workflowstatus bearbeiten** · **Rollen** · Attributwerte · **Notizdokumente** · **Markup** (Rotstift) · Löschen. Weitere Menübänder: Zuordnungen · Eingabe · Ausgabe |
| **Reiter** | Erweiterte Maske · Grafik · Verwendete Artikel · **Verwendung** · **Modellstruktur** |
| **Modellstruktur** | Baum **Dokument → Artikel → Unterartikel**, z. B. `DN-000001` (HiCAD-Szene) → `SN-000001` Aufsteckgetriebe → `SN-000005` Ritzelbaugruppe → `DIN 625 - 6005` Rillenkugellager. Spalten: Anzahl, Dokumentnummer, Artikelnummer, Status, Workflow, Benennung, Bezeichnung, Normbezeichnung, **Stücklistenrelevanz** |

**Was die Modellstruktur über HELiOS zeigt:**
- **Eine HiCAD-Szene ist ein Dokument, ihre Teile sind Artikel.** Nur **referenzierte Teile** (Symbol Ⓡ) haben ein eigenes Dokument (`SN-000009` → `DN-000014`). Baugruppen innerhalb der Szene sind Artikel ohne eigenes Dokument. Das entspricht Stufe 1 aus Konzept §7.3.
- **Normteile sind eigene Artikel** mit eigenem Nummernkreis (`TN-28016`) und Normbezeichnung (`DIN 625 - 6005`), ohne Dokument. Sie sind direkt freigegeben (Haken statt Kreis im Workflow-Symbol).
- **Gruppierungen aus dem CAD** erscheinen als Strukturknoten ohne Artikel („VERSCHRAUBUNG“, „Schraubverbindung“). Die Mengen stehen an den Positionen (Anzahl 2, 4).
- **Stücklistenrelevanz** ist ein Merkmal der Position, nicht des Artikels.
- **Hinweissymbol ⚠** an Dokumenten und Strukturknoten. Die genaue Bedeutung lässt sich aus dem Bild nicht ablesen (vermutlich ein abweichender oder veralteter Stand). Bitte in HELiOS nachschlagen, bevor wir eigene Hinweise festlegen.
- **Vorlagen für neue Dokumente:** Die HiCAD-Installation enthält `C:\HiCAD\HeliosMusterdateien` (HiCAD-Konstruktion, Excel, Word, Text), also „Neues Dokument aus Vorlage“.

### 8.2 Abgleich mit PDM W+E

| HELiOS | PDM W+E heute | Bewertung |
|---|---|---|
| Projektexplorer, Projektkontext | ✅ Projekte, automatische Zuordnung über den Auftragsordner | Bei uns **besser**: keine Handarbeit. Es fehlen Unterobjekte am Projekt (Einstellungen, gespeicherte Suchen) |
| Dokumente mit Nummer, Index, Status, Gesperrt von | ✅ `D000001`, Index `001`, Status, Sperre | Entspricht. Es fehlen **Dokumenttyp** als eigene Klasse (heute nur Art + CAD-System) und „Datei geändert am“ |
| **Artikel** (`SN-`, `TN-`), Teiletyp, Normbezeichnung | ❌ nur das Feld „Sachnummer“ am Dokument | **Größte Lücke.** Ohne Artikel gibt es keine Stückliste, keinen ERP-Abgleich und keinen gemeinsamen Artikel für HiCAD und Inventor. Im Konzept (§5.1) vorgesehen, noch nicht gebaut → **E8** |
| Artikel / Dokumente **Kombi** | ❌ | Kommt mit E8 |
| **Modellstruktur**, Verwendete Artikel, Produktexplorer | Teilweise: Referenzen und „Verwendet in“ auf **Dateiebene** | Strukturbaum mit Mengen und Stücklistenrelevanz fehlt → **E9** |
| **Ziele / Quellen** (typisierte Beziehungen, z. B. „Bauteil-Konstruktion“) | Einzelne Reiter: Referenzen, Verwendet in, Zeichnungen/Modelle | Fachlich ähnlich, aber nicht verallgemeinert. Ableitungen (E4) und Artikel (E8) brauchen dieselbe Mechanik → **E10** |
| **Blattstruktur** | ✅ Reiter „Blätter“ (seit E3) | Entspricht |
| **Grafik** (Vorschau), Drucken | ✅ Vorschau, Miniaturen | Drucken und Markup fehlen → später |
| **Maske / Erweiterte Maske** | Reiter „PDM-Felder“, „Eigenschaften (Datei)“ | Feste Oberfläche. Konfigurierbare Masken je Klasse fehlen → **E11** |
| **Artikel- und Dokumentklassen** | ❌ | → **E11** |
| **Ansichten** („Standard“) mit Filter | ❌ feste Spalten | Gespeicherte Spalten- und Filtersätze → **E11** |
| **Mappen** (Mappenexplorer) | ❌ | Freie Sammlungen quer zu Projekten (z. B. „Angebot Kunde X“, „Wiederholteile“) → **E11** |
| **Workflow-Symbol, Workflowstatus, ToDo** | Status und Aktionen (Prüfen, Freigeben …), kein Aufgabeneingang | Aufgaben je Person bzw. Rolle fehlen → **E12** |
| Benutzer, **Gruppe, Rollen** | Windows-Anmeldung, Vier-Augen-Prinzip | Rechte je Rolle × Status fehlen (Konzept §5.5) → **E12** |
| **Jobübersicht** (Spooler), **Konvertierungsoptionen** | Geplant in E4 | E4 um Jobübersicht und Ableitungs-Einstellungen je Projekt ergänzen |
| **Arbeitsbereich anzeigen** | Einchecken aus dem Arbeitsordner, aber keine Übersicht | Lokal vs. Tresor (neu, geändert, veraltet, nicht eingecheckt) → **E13** |
| **Vormerken**, Notizdokumente, Markup, Replikation | ❌ | Vormerken → E13. Notizen und Markup später. Replikation ist nicht nötig (ein Standort) |
| Vorlagen (`HeliosMusterdateien`) | ❌ | „Neu aus Vorlage“ mit Nummer → E13 |
| — | ✅ **Abgleich PDM-Feld ↔ Dateiwert**, ✅ Zeichnung „aktuell / veraltet“, geplant: **Umlauf-Vermerk** (E5) | In den Bildern von HELiOS so nicht zu sehen. Beibehalten |

### 8.3 Leitlinien für die Übernahme

1. **Artikel und Dokument trennen** wie in HELiOS (Konzept §1 Punkt 5). Die Datei bleibt das Dokument, der Artikel ist das, was gefertigt oder gekauft wird. Beide sind über eine typisierte Beziehung verbunden („Bauteil-Konstruktion“ = Hauptdokument).
2. **Automatisch statt von Hand:** Artikel und Struktur entstehen beim Einchecken aus dem CAD (Inventor: Teile und Stückliste, HiCAD: Teilestruktur der Szene). Niemand legt Artikel doppelt an.
3. **Eine Beziehungsmechanik für alles:** Referenz, Zeichnung → Modell, Ableitung → Quelle, Dokument → Artikel, Artikel → Unterartikel. Die Reiter (Ziele, Quellen, Struktur, Verwendung) sind nur Sichten darauf.
4. **Konfigurieren statt programmieren** nur dort, wo es sich lohnt: Klassen, Masken und Ansichten ja. Eine freie Workflow-Modellierung vorerst nicht, der feste Ablauf In Arbeit → In Prüfung → Freigegeben reicht für einen kleinen Betrieb.
5. **Oberfläche nach dem bewährten Muster** (Explorer links, Listen in der Mitte, Detail und Beziehungen rechts), aber schlanker: ohne Replikation und ohne Admin-Menüband für normale Nutzer.

Zielbild des Explorers nach E8–E13:

```
┌ Projekte | Mappen | Produkte | Klassen | ToDo (3) ┐┌ Artikel ──────────────────────────────┐┌ Detail ─────────────────────┐
│ ▾ 25031 Günster                                  ││ SN-000101 25031 Baugruppe  001 ● frei ││ Maske | Grafik | Ableitungen│
│     Konvertierungsoptionen                       ││ SN-000102 Blech_1000       001 ● frei ││ [ Vorschau ]                │
│     Gespeicherte Suchen                          │├ Dokumente ────────────────────────────┤├ Ziele | Quellen | Struktur  │
│ ▸ 25033 EWM                                      ││ D000001 25031.idw  Inventor-Zeichnung ││ | Blätter | Verwendung      │
└──────────────────────────────────────────────────┘└───────────────────────────────────────┘└─────────────────────────────┘
 Ansicht: [Standard ▾] [Filter]      Statusleiste: 2 Jobs laufen · Arbeitsbereich: 3 Dateien nicht eingecheckt
```

### 8.4 Neue Etappen E8–E13

| Etappe | Inhalt | Aufwand* | Abnahme (Beispiele) |
|---|---|---|---|
| **E8 Artikelstamm** | Artikel mit Nummernkreis (`SN-`, Entscheidung 9), Index, Status, Benennung, Teiletyp (Produkt/Baugruppe/Teil/Normteil/Kaufteil), Normbezeichnung. Beziehung Dokument ↔ Artikel mit Hauptdokument. Beim Einchecken automatisch: Inventor-Teil/-Baugruppe → Artikel (`Part Number` als Sachnummer), HiCAD-Szene → Artikel je Teil (Spike-Code). Die Freigabe des Artikels folgt seinem Hauptdokument. Explorer: Artikelliste, Kombi-Ansicht | 3 Wochen | 25031 einchecken → Artikel für Baugruppe und beide Bleche, je mit Hauptdokument; der Artikel `Blech_1000` zeigt Modell und Zeichnung |
| **E9 Modell- und Produktstruktur** | Struktur aus dem CAD je Version: Positionen mit Menge, Pos.-Nr., Stücklistenrelevanz, Gruppenknoten. Normteile als Artikel (`TN-`, Entscheidung 10). Reiter „Modellstruktur“, „Verwendete Artikel“, „Verwendung“, Produktexplorer. Stücklistenexport CSV/Excel | 2–3 Wochen | Struktur von 25031 und 26001 im PDM wie im CAD, Mengen stimmen; der Export ergibt die Stückliste ohne Abtippen |
| **E10 Beziehungen (Ziele/Quellen)** | Allgemeine, typisierte Beziehungstabelle (Referenz, Zeichnung, Ableitung, Bauteil-Konstruktion, frei: Datenblatt, Prüfbericht). Bestehende Reiter darauf umstellen, neue Reiter „Ziele“ und „Quellen“ | 1–1,5 Wochen | Ein Datenblatt-PDF frei an einen Artikel hängen; eine Ableitung erscheint unter „Ziele“ der Zeichnung |
| **E11 Klassen, Masken, Ansichten, Mappen** | Dokument- und Artikelklassen mit eigenen Feldern (aufbauend auf den Felddefinitionen aus E1), Maske je Klasse, gespeicherte Ansichten (Spalten + Filter, persönlich und für alle), Mappen als freie Sammlungen, gespeicherte Suchen am Projekt | 3–4 Wochen | Klasse „Blechteil“ mit Material, Dicke, Oberfläche; Ansicht „Offene Freigaben“; Mappe „Wiederholteile“ |
| **E12 Workflow-Aufgaben, ToDo, Rollen** | Aufgaben beim Statuswechsel (Prüfen, Freigeben) an Rolle oder Person, ToDo-Liste mit Zähler, Benachrichtigung; Rollen (Konstrukteur, Prüfer, Admin) × Status × Objekttyp; Gruppe in der Titelleiste | 2–3 Wochen | „Zur Prüfung“ erzeugt eine Aufgabe beim Prüfer; ohne Prüferrolle ist Freigeben nicht möglich |
| **E13 Arbeitsbereich, Hinweise, Vorlagen** | Ansicht „Arbeitsbereich“ (lokal neuer / geändert / veraltet / nicht im PDM), Hinweissymbole in den Listen (Zeichnung veraltet, Ableitung veraltet, Feld weicht ab), Vormerken (Merkliste), „Neu aus Vorlage“ mit Nummer | 1,5–2 Wochen | Eine geänderte, nicht eingecheckte Datei von 25031 wird gelistet; ⚠ an `25031.idw`, wenn die Baugruppe neuer ist |

**E4 wird ergänzt um** eine **Jobübersicht** (Warteschlange, laufend, Fehler, erneut starten) und **Konvertierungsoptionen je Projekt** (Formate, Zielordner, Stempel), wie im HELiOS-Projektbaum.

**Empfohlene Reihenfolge** (ergänzt um I1, siehe §9.5): **I1** → E4 (Ableitungen, wie geplant) → **E8 Artikel** → **E9 Struktur** → E10 → E5 → E6 → E12 → E11 → E13 → E7. Begründung: Artikel und Struktur verändern das Datenmodell. Je früher sie kommen, desto weniger muss später umgebaut werden, und E6 (Eigenschaften übertragen) sowie die ERP-Schnittstelle bauen auf dem Artikel auf. E4 bleibt vorn, weil die Ableitungen sofort im Alltag helfen und keinen Artikel brauchen.

**Gesamtaufwand:** E8–E13 zusätzlich ca. **13–17 Wochen**, zusammen mit E1–E7 ca. **26–34 Wochen** für eine Person.

---

## 9. Auslieferung: Installation als Windows-Programm

**Vorgabe (10.11.2026):** PDM W+E wird als **Programm mit Setup (`.exe`) auf einem Windows-Rechner installiert**. Es braucht keinen Linux-Server, kein Docker, keinen IIS und keine Cloud, und es muss kein .NET vorinstalliert sein.

### 9.1 Was installiert wird

Es gibt **ein Setup** `PDM-WE-Setup-<Version>.exe` mit drei wählbaren Bausteinen:

| Baustein | Programm | Läuft als | Wo |
|---|---|---|---|
| **Server** | `PdmServer.exe` | **Windows-Dienst** „PDM W+E Server“ (startet mit Windows, ohne Anmeldung) | auf **einem** Rechner im Netz (Server-PC oder ein dauerhaft laufender Arbeitsplatz) |
| **Arbeitsplatz** | `PdmExplorer.exe` + Inventor-Add-in + HiCAD-Plugin | Programm im Startmenü; die Add-ins werden in Inventor und HiCAD eingetragen | auf **jedem** CAD-Arbeitsplatz |
| **Job-Worker** (ab E4) | `PdmWorker.exe` | Programm in der Benutzersitzung (Inventor braucht eine Sitzung), Autostart | auf einem Rechner mit Inventor bzw. HiCAD (Entscheidung 8: vorerst der CAD-Rechner) |

**Installationsarten** im Setup:
- **Alles auf diesem Rechner** (Standard für den Start, **Entscheidung 11: auf dem CAD-Rechner**): Server + Arbeitsplatz + Worker auf einem PC. Für ein kleines Team reicht das.
- **Nur Arbeitsplatz**: für weitere Rechner. Das Setup fragt nach der Serveradresse (z. B. `http://cad-pc01:5189`) und prüft die Verbindung.
- **Nur Server**: für einen eigenen Server-PC.

### 9.2 Was das Setup einrichtet

| Punkt | Umsetzung |
|---|---|
| **Programme** | .NET **self-contained** veröffentlicht (Laufzeit eingebaut), nach `C:\Program Files\PDM W+E\` |
| **Einstellungen, Protokolle** | `C:\ProgramData\PDM W+E\` (`appsettings.json`, `logs\`). Updates überschreiben das nicht |
| **Datenbank** | Auswahl im Setup: **vorhandene PostgreSQL** (hier vorhanden, Dienst `postgresql-x64-17`) oder **Einzelplatz mit SQLite** zum Ausprobieren. Bei PostgreSQL legt das Setup Datenbank `pdm_we` und Rolle `pdm_app` an. Das Admin-Passwort tippt der Anwender im Setup-Dialog selbst ein, es wird nicht gespeichert. Das Schema legt der Server beim ersten Start an (Migrationen laufen schon heute beim Start: `Pdm:Database:MigrateOnStartup`) |
| **Dateitresor** | Ordner frei wählbar, Standard `C:\PDM\Tresor` (besser eine eigene Platte oder ein NAS-Pfad). Schreibrechte nur für das Dienstkonto, alle anderen kommen nur über den Server an die Dateien |
| **Netzwerk** | Port wählbar (Standard 5189), Windows-Firewall-Regel nur für das lokale Netz. HTTPS optional mit Firmenzertifikat. Arbeitsplätze verwenden einen **festen Servernamen** (Frage 13), nicht den Rechnernamen des CAD-PCs |
| **Server auf dem CAD-Rechner** | Das Setup prüft die Energieeinstellungen (kein Ruhezustand, solange der Dienst läuft) und weist darauf hin, dass der Rechner für die anderen eingeschaltet bleiben muss. Die Sicherung geht auf ein zweites Ziel (NAS oder externe Platte), weil ein Arbeitsplatz-PC kein ausfallsicherer Server ist |
| **Anmeldung** | Windows-Anmeldung wie bisher (Negotiate), keine eigenen Passwörter. Der erste Benutzer, der das Setup ausführt, wird PDM-Administrator |
| **CAD-Anbindung** | Inventor: `.addin`-Datei in `C:\ProgramData\Autodesk\Inventor 2025\Addins\`. HiCAD: Eintrag in `C:\HiCAD\exe\Plugins\Plugins.config` (wie beim Spike-Plugin). Nur wenn das jeweilige CAD gefunden wird. Vorher wird eine Sicherung der Datei angelegt |
| **Sicherung** | Option „Tägliche Sicherung“: Aufgabe in der Windows-Aufgabenplanung (Datenbank-Dump + Tresor-Abgleich auf ein Ziel nach Wahl), mit Prüfbericht im Explorer |
| **Startmenü** | „PDM W+E Explorer“, „Server-Status“ (öffnet `/api/info`), „Protokolle“ |

### 9.3 Updates und Deinstallation

- **Update = neues Setup ausführen.** Es erkennt die vorhandene Installation, stoppt den Dienst, tauscht die Programme, startet den Dienst. Datenbank-Migrationen laufen beim Start automatisch. Vorher legt das Setup eine Sicherung der Datenbank an.
- **Versionsprüfung:** Explorer, Add-ins und Worker melden ihre Version an den Server. Passt sie nicht, kommt der Hinweis „Bitte Arbeitsplatz aktualisieren“ statt eines unklaren Fehlers.
- **Deinstallation** (`Deinstallieren.ps1` im Programmordner, Eintrag in „Apps und Features“) entfernt Programme, Dienst, Firewall-Regel, Sicherungsaufgabe, Verknüpfungen und den Eintrag. **Datenbank, Tresor und Einstellungen bleiben immer erhalten**, das Skript zeigt am Ende, wo sie liegen. Löschen der Daten ist bewusst Handarbeit.

### 9.4 Technik

| Thema | Wahl | Begründung |
|---|---|---|
| Installationspaket | **Eigenes Setup-Programm** (`src/Pdm.Setup`, .NET 8, WPF), self-contained als **eine** exe, Programme als eingebettete `payload.zip` | Keine Kosten und keine Lizenzfrage (WiX ab v6 mit Wartungsgebühr, siehe Befunde), kein Fremdwerkzeug. Dienst, Firewall, Rechte, Aufgabenplanung über Windows-Bordmittel (`sc.exe`, `netsh`, `schtasks`). Probeinstallation `/sandbox` ohne Systemeingriffe für Tests |
| Server als Dienst | `Microsoft.Extensions.Hosting.WindowsServices` (`UseWindowsService()`) | Gleicher Code wie heute. Zum Testen weiter als Konsolenprogramm startbar |
| Ein Programm je Rolle | `PdmServer.exe`, `PdmExplorer.exe`, `PdmWorker.exe`, je self-contained, x64 | Keine .NET-Installation nötig. HiCAD-Plugin bleibt `net48` (HiCAD bringt .NET Framework mit) |
| Code-Signatur | **Vorerst keine** (Entscheidung 12). Signierschritt im Build vorbereitet, standardmäßig aus | Keine zusätzlichen Kosten. Statt Signatur: SHA-256-Prüfsummen jeder Version, im Setup-Ordner und im Explorer („Über“) sichtbar |
| Build | Skript `build\Build-Setup.ps1`: Tests → Server und Explorer self-contained veröffentlichen → `payload.zip` → Setup-exe → SHA-256-Prüfsumme in `artifacts\`. Mit `-Sign` später zusätzlich signieren | Jede Version ist reproduzierbar und lässt sich wieder herstellen |

**Code-Signatur (Entscheidung 12: vorerst nicht)**

- **Folge ohne Signatur:** Beim Ausführen des Setups zeigt Windows „Unbekannter Herausgeber“, bei Dateien aus dem Internet zusätzlich die SmartScreen-Warnung („Weitere Informationen“ → „Trotzdem ausführen“). Bei Installation von eurer Netzwerkfreigabe tritt SmartScreen in der Regel nicht auf. Für ein internes Werkzeug auf wenigen Rechnern ist das vertretbar.
- **Echtheit trotzdem prüfbar:** Zu jeder Version gibt es eine Prüfsummen-Datei. Das Setup liegt nur an einer Stelle (Freigabe auf dem Server bzw. CAD-Rechner) mit Schreibrecht nur für Administratoren.
- **Später nachrüstbar, ohne Umbau:** Der Build hat den Schalter `-Sign` schon. Seit Juni 2023 muss der Signaturschlüssel in Hardware liegen (Token oder HSM), deshalb kommen dann nur diese Wege in Frage:
  - **Azure Artifact Signing** (früher „Trusted Signing“, seit Januar 2026 auch in Europa verfügbar): Schlüssel in der Cloud, signiert automatisch im Build, laut Microsoft ca. 9,99 US$ pro Monat im Basic-Tarif.
  - **OV-Zertifikat einer Zertifizierungsstelle** (z. B. Certum, Sectigo, DigiCert) auf USB-Token, jährliche Kosten.
- **Wann es sich lohnt:** wenn das Setup an Kunden oder Partner geht, aus dem Internet geladen wird oder die IT signierte Software verlangt.

### 9.5 Etappe I1 Installationspaket

| Etappe | Inhalt | Aufwand* | Abnahme |
|---|---|---|---|
| **I1 Setup Server + Explorer** | Server als Windows-Dienst, Einstellungen unter `ProgramData`, Setup mit den Arten „Server und Arbeitsplatz“, „Nur Arbeitsplatz“ und „Nur Server“, PostgreSQL oder SQLite, Tresor-Ordner, Firewall, Startmenü, Update und Deinstallation, Versionsprüfung, Prüfsummen je Version, **Sichern/Wiederherstellen für den späteren Umzug** | 2 Wochen | Auf einem frischen Windows-Rechner (ohne .NET, ohne Visual Studio): Setup ausführen (Hinweis „Unbekannter Herausgeber“ bestätigen) → Explorer starten → 25031 einchecken. Update auf die nächste Version behält alle Daten. Deinstallation lässt Tresor und Datenbank stehen. Probe-Umzug auf einen zweiten Rechner: Arbeitsplatz findet nach Änderung des Servernamens alle Daten wieder |
| I1 wächst mit | Worker (mit E4), Inventor-Add-in (Phase 2), HiCAD-Plugin (Phase 3), Sicherung | je 1–3 Tage | Jeder neue Baustein ist im selben Setup wählbar |

**Einordnung:** I1 kommt **vor E4**. Danach wird jede Etappe als installiertes Programm getestet statt aus Visual Studio, und ein Pilotbetrieb mit echten Aufträgen kann früh beginnen. Neue Reihenfolge: **I1** → E4 → E8 → E9 → E10 → E5 → E6 → E12 → E11 → E13 → E7.

### 9.6 Späterer Umzug auf einen eigenen Server (Entscheidung 11)

Vorbereitet ab I1, damit der Umzug später ein Nachmittag ist und kein Projekt:

1. **Fester Servername von Anfang an** (Frage 13): Arbeitsplätze kennen nur `pdm-server`, nicht den CAD-Rechner. Beim Umzug wird nur der Name im Netz umgestellt.
2. **Daten getrennt von den Programmen:** Datenbank, Tresor (`C:\PDM\Tresor` oder besser eine eigene Platte) und Einstellungen (`C:\ProgramData\PDM W+E`). Programme lassen sich jederzeit neu installieren.
3. **Umzug in vier Schritten:** im Explorer bzw. Startmenü „Sicherung erstellen“ (Datenbank-Dump + Tresor + Einstellungen, mit Prüfsummen) → auf dem neuen Server Setup „Nur Server“ mit „Aus Sicherung wiederherstellen“ → Servernamen umstellen → auf dem CAD-Rechner den Baustein Server abwählen (Arbeitsplatz und Worker bleiben).
4. **Prüfung nach dem Umzug:** Der neue Server vergleicht alle Tresor-Prüfsummen mit der Datenbank und meldet Abweichungen, bevor er Check-ins annimmt.
5. **Worker:** bleibt zunächst auf dem CAD-Rechner (Entscheidung 8), weil Inventor eine Benutzersitzung braucht. Ob er mit auf den Server zieht, hängt von der Lizenzfrage ab (Risiko R1).
