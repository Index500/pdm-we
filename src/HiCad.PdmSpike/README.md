# HiCAD-Spike-Plugin (PDM W+E)

Technischer Test, ob sich HiCAD 2026 über die offizielle .NET-API an ein eigenes PDM anbinden lässt.
Bezug: [PDM-Konzept.md, Abschnitt 7.3](../../PDM-Konzept.md) (7 Spike-Fragen).

Das Plugin **verändert nichts automatisch**. Es protokolliert und exportiert nur. Einzige Ausnahme ist der
Knopf *Attribut-Schreibtest*: Er setzt am aktiven Teil das Attribut `PDM_SPIKE_TEST`. Dafür eine **Testszene / Kopie** verwenden.

## Was bereits per Doku/Reflection geklärt ist (09.11.2026)

| Thema | Befund |
|---|---|
| Plugin-Mechanismus | .NET-Plugins werden über `C:\HiCAD\exe\Plugins\Plugins.config` geladen und implementieren `ISD.Plugin.IPlugin` (WPF-Oberfläche `UserInterface`, `UserMenu`, `Initialize(IPluginHost)`). ISDs eigene Plugins (SmCost, MCP-Server) funktionieren genauso. |
| Zugriff auf HiCAD | `GenericFactory<ScriptContext>.Create("UnconstrainedContext")`, derselbe Weg wie in ISDs SmCost-Plugin |
| Ereignisse | **statisch** auf `UnconstrainedContext`: `BeginSceneSave`, `SceneSaved`, `EndSceneSave`, `BeginRefPartSave`, `RefPartSaved`, `EndRefPartSave`, `SceneSlotChanged`, `Closing` (abbrechbar). Speichern selbst ist **nicht** abbrechbar. |
| Daten | `Scene.Name` = Dateiname der Szene, `Scene.MainNodes` / `Node.SubNodes` = Teilestruktur, `Node.AttributeSet` (lesen/schreiben über `GetValue<T>`/`SetValue<T>`), `Node.Reference` → `PartReference.Location` (Pfad der .KRA, leer = interne Referenz), `VersionNumber` |
| Laufzeit | .NET Framework 4.x, x64, API-Assemblies Version 17.0.0.0 |
| Dateien | 23 API-Assemblies + XML-Doku in `C:\HiCAD\exe\API`, Hilfe in `C:\HiCAD\docu\API\*.chm` |

## Bauen

Kein SDK nötig, es wird der C#-Compiler des .NET Frameworks verwendet:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Ergebnis: `bin\HiCad.PdmSpike.dll`

## Installieren / Entfernen

HiCAD vorher **beenden**. Falls `C:\HiCAD` schreibgeschützt ist, PowerShell als Administrator starten.

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

`install.ps1` legt einmalig `Plugins.config.vor-pdm-spike.bak` an, kopiert die DLL nach `C:\HiCAD\exe\Plugins`
und fügt **eine** Zeile in `Plugins.config` ein. `uninstall.ps1` entfernt genau diese Zeile wieder.
Die Datei ist danach byte-identisch zum Original (an einer Kopie getestet).

## Testablauf und Prüfprotokoll

Protokoll: `%LOCALAPPDATA%\PdmWE\HiCadSpike\spike.log` · JSON-Exporte: `%LOCALAPPDATA%\PdmWE\HiCadSpike\exports\`

| # | Schritt | Erwartung / was zu prüfen ist | Ergebnis |
|---|---|---|---|
| 1 | HiCAD starten | Im Protokoll: `Plugin geladen`, `Host ist bereit`, `Ereignisse angemeldet`, `Kontext erzeugt` (→ API/Lizenz ok). Bei `FEHLER` die Zeile notieren. | ✅ 09.11.2026: alle vier Meldungen ohne Fehler. HiCAD 2026 = Version 31.2.1 (Kontext 31.2.1.412). Plugin wird ~0,1 s nach Start geladen, Host-Ready nach ~13 s. **API mit vorhandener Lizenz nutzbar.** |
| 2 | Plugin-Fenster/-Menü suchen | Wo zeigt HiCAD Plugins an (Andockfenster, Menü, Funktionssuche nach „PDM-Spike“)? → Frage 1: Eigene Oberfläche möglich? | ✅ 09.11.2026: Fenster „PDM W+E Spike“ erscheint automatisch als Andockfenster rechts, Knöpfe funktionieren. Menü wird von HiCAD angefordert, Anzeigeort noch prüfen (vermutlich Menüband *Konstruktion → Sonstiges → Plugins*). Hinweis: HiCAD hat 96 Szenen-Slots (95 leer), leere Slots werden ab v0.1.1 nicht mehr einzeln protokolliert. |
| 3 | Testszene mit Baugruppe **und referenzierten Teilen (.KRA)** öffnen, *Szene analysieren* | JSON im Exportordner: Struktur vollständig? Attribute wie Sachnummer/Benennung erkennbar (Attributnamen notieren!)? Referenzen mit Pfad + SHA-256? Dauer (`dauerMs`)? → Fragen 3 + 4 | ✅ Lesen, 09.11.2026, Szene 26001.SZA: 20 Knoten, 476 Attribute, 6 Zeichnungsblätter, Datei-Hash ok, **33 ms**. Struktur, Teiletypen, Positionsnummern, Normteile inkl. Katalogbezug vollständig lesbar. ⚠️ Szene enthält **keine** referenzierten Teile (.KRA), Frage 4 also noch offen. Details unten unter „Befunde Szene 26001“. |
| 4 | Ein Teil aktivieren, *Attribut-Schreibtest* | Protokoll: „wirkt DIREKT“ oder „Schreiben FUNKTIONIERT“? In HiCAD Attribute des Teils öffnen: `PDM_SPIKE_TEST` sichtbar? | ✅ 09.11.2026 an Teil „Lagerbock“ (Pos. 1002) in 26001_TEST.SZA: `SetValue` **wirkt direkt auf das Modell**, kein Zurückschreiben nötig. HiCAD setzt Teil und Szene korrekt auf „geändert“. Nach dem Speichern steht das Attribut im Export. |
| 5 | Szene speichern, schließen, neu öffnen | Ist `PDM_SPIKE_TEST` noch da? Danach *Testattribut entfernen* und speichern. → Frage 3 (Schreiben persistent) | ✅ 09.11.2026: Gespeichert (21:42), HiCAD beendet, neu gestartet, Szene neu geöffnet, erneut gespeichert (21:58). Der Export enthält `PDM_SPIKE_TEST = "Spike 2026-11-09T21:42:18"` am Lagerbock. **Per API geschriebene Attribute bleiben dauerhaft in der .SZA erhalten.** Damit kann das PDM Sachnummer/Index ins Modell schreiben. ⚠️ Nebenbefund: In der zweiten HiCAD-Sitzung kamen Klicks auf die Plugin-Knöpfe nicht an, während die Ereignisse weiter funktionierten. Untersuchung mit Diagnoseversion 0.1.2. |
| 6 | Szene speichern (Strg+S) | Reihenfolge `BeginSceneSave → SceneSaved → EndSceneSave` im Protokoll, automatischer Export „nach-speichern“ → Frage 2 | ✅ 09.11.2026: Reihenfolge exakt so, Export nach dem Speichern in **3 ms**. **„Speichern unter“ ist erkennbar:** `BeginSceneSave` meldet den alten Namen (26001.SZA), `SceneSaved` den neuen (26001_TEST.SZA). Das Original blieb unverändert. |
| 7 | Referenziertes Teil ändern und speichern | `BeginRefPartSave / RefPartSaved (mit Pfad + Version) / EndRefPartSave` → Frage 2 + 4 | |
| 8 | Große Baugruppe analysieren | `dauerMs` und Knotenanzahl notieren (Performance für Check-in) | |
| 9 | Zwischen zwei offenen Szenen wechseln | `SceneSlotChanged` im Protokoll | |
| 10 | HiCAD beenden | `Closing` im Protokoll | ✅ 09.11.2026: `Closing` kommt vor dem Beenden, danach wird das Plugin sauber beendet (`Dispose`). ⚠️ **Es gibt kein Ereignis „Szene geöffnet“.** Das Öffnen von 26001_TEST.SZA nach dem Neustart erzeugte keinen Eintrag, `SceneSlotChanged` kam nicht. → Das PDM muss das Öffnen über einen eigenen Befehl „Öffnen aus PDM“ steuern oder die aktive Szene regelmäßig abfragen. |

**Danach** bitte `spike.log` und ein bis zwei JSON-Exporte zurückgeben (oder einfach im Ordner lassen, sie liegen lokal).
Daraus ergibt sich die Go/No-Go-Bewertung für die HiCAD-Anbindung.

## Befunde Szene 26001 (09.11.2026)

**Arbeitsweise heute:** Eine Szene (`.SZA`) je Auftrag, abgelegt im OneDrive-Auftragsordner (`…\Aufträge\2026\26001 - …\06_Zeichnungen\26001.SZA`).
Alle Teile liegen **intern** in der Szene, es gibt keine referenzierten `.KRA`-Dateien. Die Werkstattzeichnungen sind
Blätter **in** der Szene (Blattnamen = Positionsnummern 1000–1003). Das passt zu **Stufe 1** des Konzepts (Szene = Dokument,
interne Teile = Artikel im PDM).

**Teilestruktur:** Hauptbaugruppe → Baugruppe „Lagerbock“ (Pos. 1) → 4 Eigenfertigungsteile (Pos. 1000–1003),
2 Lager, 12 Normteile (Pos. 10000–10002, Typ `StandardPart`, mit Katalogbezug `TABLEID`/`ITEMID`).

**Attribut-Zuordnung (abgeleitet aus den Werten, in HiCAD noch zu bestätigen):**

| HiCAD-Attribut | Bedeutung (vermutet) | Beleg |
|---|---|---|
| `$BB` | Bezeichnung / Benennung | „Welle“, „Deckel - Festlager“ |
| `%02` | Positionsnummer | identisch mit `PartProperties.ItemNumber` (1000–1003, 10000+) |
| `$02` | Stücklistentext „Menge x Bezeichnung“ | „1x Welle“ |
| `$05` | Teileart / Kategorie | „Baugruppe“, „Scheiben“, „Zylinderkopfschrauben“ |
| `§01` | Gewicht [kg] | Welle 0,291 kg ↔ `§20` 37 115 mm³ × 7,85 g/cm³ = 0,291 kg ✓ |
| `§20` | Volumen [mm³] | s. o. |
| `§10` | Oberfläche [m²] | |
| `§02`/`§03`/`§04` | Abmessungen (Hüllquader) [mm] | Welle 69 × 35 × 35 |
| `$CompDrwName`, `%VS_ID` | Verknüpfung zur Werkstattzeichnung | IDs je Position |
| `TABLEID`, `ITEMID`, `$PTK` | Normteil-Katalogbezug, Normteil-Kategorie | nur bei Normteilen |
| `$DSTV_N`, `$DSTV_T` | Stahlbau-/DSTV-Angaben | |
| `$TN` | interne ID bzw. Vorlagenname | „842316025“, „Rotationsteil_0“, **nicht** als Sachnummer brauchbar |

**Wichtige Erkenntnisse für das PDM:**

1. **Es gibt heute keine Sachnummer im Modell.** Kein Attribut trägt eine Artikel-/Zeichnungsnummer, die Positionsnummer ist nur innerhalb des Auftrags eindeutig. → Das PDM muss die Nummernvergabe einführen und die Nummer als eigenes Attribut (z. B. `$PDM_SACHNR`) ins Teil schreiben. Der Schreibtest (Schritt 4/5) ist deshalb entscheidend.
2. **Werkstoff fehlt im Export.** Er steht nicht in den Attributen, sondern vermutlich in `PartProperties.Material`. → Im nächsten Plugin-Stand mit auslesen.
3. **Die Kugellager 6305-2RS1-SKF sind nicht stücklistenrelevant** (Pos. 0, `NotRelevant`). Sie würden in einer Stückliste fehlen. → Typischer Fall für eine PDM-Plausibilitätsprüfung beim Einchecken („Kaufteil ohne Position“).
4. **Ablage in OneDrive:** CAD-Dateien in einem synchronisierten Ordner sind anfällig für Sync-Konflikte. Das PDM löst das ab. Für die Migration ist die Struktur `Aufträge\Jahr\Nr - Name\06_Zeichnungen` gut maschinell auswertbar.
5. **Performance unkritisch:** 33 ms für 20 Knoten inkl. Datei-Hash.

## Befund Threading / Knöpfe (Diagnoseversion 0.1.2, 09.11.2026)

- **Plugin und HiCAD laufen auf demselben UI-Thread** (Thread 1, STA, `DispatcherSynchronizationContext`). Das Plugin-Fenster wird ebenfalls auf Thread 1 erzeugt.
  → Alle API-Aufrufe sind dort sicher. **Aber:** Jede längere Aktion im Plugin blockiert HiCAD. Im echten PDM müssen Netzwerk-Uploads, Hash-Berechnung großer Dateien usw. **im Hintergrund** laufen. Nur das Auslesen der HiCAD-Daten bleibt auf Thread 1.
- Die Knöpfe funktionieren in 0.1.2 sofort (2 × „Kontextinfo“ ok, Maus → Klick → Aktion in ~0,1–0,2 s).
- Das Ausbleiben der Klicks in der vorherigen Sitzung (21:43–21:58) ließ sich **nicht reproduzieren**. Eine Thread-Ursache ist ausgeschlossen. Wahrscheinlich hat ein aktiver HiCAD-Modus oder der Fokus den Klick abgefangen. Die Klick-Protokollierung bleibt drin, damit ein erneutes Auftreten sofort eingeordnet werden kann.

## Noch offen (nicht durch dieses Plugin beantwortet)

- **Eigene Ribbon-Registerkarte:** Die Plugin-API bietet Andockfenster und Menü. Ob/wie sich Ribbon-Befehle ergänzen lassen (HiCAD-GUI-Creator / Funktionsaufrufe), ist separat zu klären.
- **Batch-/Hintergrundbetrieb** (PDF/DXF/NC auf einem Job-Server): Hinweise sind `HiCAD.Task.App.exe` und `UnconstrainedContext.ExecuteTask(...)`. Das wäre ein eigener Test.
- **Lizenz:** Läuft Schritt 1 ohne Fehler, ist die API mit der vorhandenen Lizenz nutzbar. Für weitere Arbeitsplätze und einen Server muss das mit ISD geklärt werden.

## Dateien

| Datei | Zweck |
|---|---|
| `PdmSpikePlugin.cs` | `IPlugin`-Implementierung, Ereignisse, Export, Schreibtest |
| `SceneAnalyzer.cs` | Liest Szene, Struktur, Attribute, Referenzen, Datei-Hashes |
| `SpikePanel.cs` | Andockbares WPF-Fenster (ohne XAML) |
| `SpikeLog.cs`, `Json.cs` | Protokoll, JSON-Ausgabe ohne Fremdbibliotheken |
| `build.ps1`, `install.ps1`, `uninstall.ps1` | Bauen, Installieren, Entfernen |

> Hinweis: Der Code nutzt bewusst nur C#-5-Syntax, weil auf diesem Rechner nur der Compiler des .NET Frameworks vorhanden ist.
> Für das spätere Produkt sollten .NET SDK und Visual Studio/Rider installiert werden.
