# Erweiterungsplan: Zeichnungen, Ableitungen, Vorschau, Eigenschaften, Projekte

**Stand:** 09.11.2026 · **Status:** Plan zur Abstimmung · Bezug: [PDM-Konzept.md](../PDM-Konzept.md), Phase 1 (Server, Tresor, Check-in, Freigabe, Explorer) ist umgesetzt.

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

### Umsetzungsstand

| Etappe | Stand |
|---|---|
| **E1 Projekte + Feldmapping** | ✅ **10.11.2026**: Projektstamm (Nummer, Bezeichnung, Kunde, Status), automatische Zuordnung über den Auftragsordner („25031 - …“ → 25031, auch nachträglich für vorhandene Dokumente), 9 Standardfelder mit Inventor-/HiCAD-Ziel, Reiter „PDM-Felder“ mit Herkunft, Dateiwert und Abgleich (✓ stimmt / ≠ abweichend / fehlt in Datei), manuelle Felder editierbar (nur in Arbeit). Zurückschreiben in die Dateien = E6/E7. |
| **E2 Vorschau** | ✅ **10.11.2026**: PNG je Version im Tresor, Miniaturen in der Liste, Vorschaubereich im Explorer, Nachreichen für unveränderte Dateien. Dazu **„Einchecken …“ im Explorer** (Übergang bis zu den Add-ins): Inventor-Referenzen per Apprentice, z. B. nur `25031.idw` gewählt → Baugruppe + 2 Bleche automatisch mit eingecheckt. |
| **Index numerisch** | ✅ **10.11.2026** (Entscheidung 1): Freigabe vergibt `001`, `002`, … Einstellbar über `Pdm:Lifecycle:RevisionScheme` (`Numeric`/`Alpha`) und `RevisionDigits` (Standard 3). |
| **E3 Zeichnungen** | ✅ **10.11.2026** (Inventor): Modellbezug aus den Referenzen der neuesten Zeichnungsversion, `GET /api/documents/{id}/drawings` (am Modell die Zeichnungen, an der Zeichnung die Modelle, je mit „aktuell / zeigt Modellversion n“). **Freigaberegel:** Hauptmodell nur mit freigegebener oder mitfreigegebener Zeichnung, und die Zeichnung muss die aktuelle Modellversion zeigen (Code `drawings-not-released`, abschaltbar über `Pdm:Lifecycle:RequireDrawingsWithModel`). Dabei behoben: Eine veraltete Referenz fiel bisher nicht auf, wenn das Kind mitfreigegeben wurde. **Blätter** als Unterobjekte je Version (`document_sheets`, `GET /api/documents/{id}/sheets?version=`): Name, Format, Lage, Maßstab, Anzahl Ansichten; Nachreichen für unveränderte Dateien. Explorer-Reiter „Zeichnungen“/„Modelle“ und „Blätter“. **Praxistest 25031:** nur `25031.idw` gewählt → 4 Dateien, Zeichnung zeigt 3 Modelle, Blatt:1 und Blatt:2 je A3 quer 1:5 (6 bzw. 3 Ansichten). Freigabe nur der Modelle abgelehnt, mit der Zeichnung alle 4 auf Index `001`. Auftragsdateien unverändert (20 Prüfsummen). HiCAD-Blätter folgen mit S1/E7. |

**Befunde aus der Umsetzung:**
- **Apprentice und Zeichnungen:** Blätter, Blattgröße und Ansichten sind lesbar. Der Ansichtsmaßstab `ScaleString` ist in Apprentice nicht umgesetzt (`E_NOTIMPL`), `Scale` liefert ihn. Der Reader liest deshalb jeden Blattwert einzeln: Ein fehlender Wert bricht das Einlesen nicht mehr ab. Vorher fiel dadurch die ganze Datei auf „nicht lesbar“, und die Referenzen fehlten.
- **Inventor-Zeichnung referenziert direkt Baugruppe und Teile** (25031.idw → iam + 2 ipt). Die Freigaberegel gilt deshalb nur für das **Hauptmodell** einer Zeichnung, also ein Modell, das nicht schon über ein anderes Modell der Zeichnung enthalten ist (hier nur die iam). Ein Blech darf also vor der Baugruppenzeichnung freigegeben werden. Im Explorer steht am Blech „über Baugruppe enthalten“.
- **OneDrive:** Der Inventor-Vorschau-Handler liefert für Dateien in OneDrive-Ordnern kein Bild (0x8004B205). Aus einer temporären Kopie klappt es (≈ 130 ms). Ist so umgesetzt. .NET meldet das OneDrive-Attribut „Reparse Point“ nicht zuverlässig, deshalb greift der Ausweg anhand des Dateityps.
- **HiCAD:** Der HiCAD-Vorschau-Handler liefert für Szenen ohne eingebettetes Bild ein **HiCAD-Werbebild**. HiCAD-Dateien bekommen deshalb keine Windows-Vorschau. Die Vorschau kommt per `SnapShot` aus dem Plugin (noch offen).
- **Konstrukteur/Freigegeben von:** werden ohne Windows-Domäne geführt (`mwagn` statt `WAGNER\mwagn`), passend zum Inventor-iProperty `Designer`.
- **Echte Daten 25031:** `Project` (Projektnummer) ist in den Dateien leer, Kunde und Projektbezeichnung (`BENENNUNG1/2`) stimmen bereits mit dem Projekt überein. Die Übertragung (E6) füllt die Lücken.

\* Aufwand für eine Person mit dem bestehenden Code als Basis. Gesamt **ca. 13–17 Wochen**. E1 und E2 sind unabhängig voneinander und können sofort starten. E4 ist die Voraussetzung für E5 und E6.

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

### Noch offen (blockieren E3/E4 nicht)

2. **Woher kommen Projekte?** Im PDM anlegen (so umgesetzt), oder später aus eurem **ERP** übernehmen (läuft auf derselben PostgreSQL)?
3. **Fest definierte Felder:** Ist die Vorschlagstabelle in §3.5 richtig? Welche weiteren Felder (Werkstoff, Oberfläche, Toleranzklasse …)?
7. **Empfänger für den Umlauf-Vermerk:** feste Liste (Fertigung, Kunde, Lieferant …) oder frei? Nötig für E5.
8. **Worker-Standort:** Annahme bis auf Weiteres: **auf dem CAD-Rechner** (sofort, ohne Zusatzlizenz).
