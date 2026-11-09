# Inventor-Spike (PDM W+E)

Technischer Test, ob und wie sich Autodesk Inventor 2025 an ein eigenes PDM anbinden lässt.
Bezug: [PDM-Konzept.md, Abschnitt 7.2](../../PDM-Konzept.md). Vorgehen analog zum [HiCAD-Spike](../HiCad.PdmSpike/README.md).

Drei Werkzeuge, alle **ohne .NET SDK** (nur .NET Framework / PowerShell 5.1):

| Werkzeug | Zweck | Braucht laufendes Inventor? |
|---|---|---|
| `Analyze-InventorFile.ps1` | Liest eine Datei inkl. aller Referenzen offline über den **Apprentice Server**: Referenzgraph, iProperties, Mengen je Baugruppe, Stückliste, SHA-256 → JSON. **Rein lesend.** | nein |
| `Test-InventorWrite.ps1` | Schreibtest an einer **Kopie**: iProperty schreiben, Referenz umbiegen (Copy-Design-Fall), Version prüfen | nein |
| `bin\InventorSpikeWatcher.exe` | Externer **Ereignis-Beobachter**: hängt sich per COM an das laufende Inventor, protokolliert Öffnen/Speichern/Schließen/Referenzauflösung und exportiert nach dem Speichern iProperties + Stückliste | ja |
| `Run-LiveTest.ps1` | Automatisierter Live-Test: startet Inventor unsichtbar, hängt den Beobachter an, öffnet Bestand nur lesend, speichert nur eine Testkopie, prüft Bestand per Prüfsumme | startet es selbst |

Ausgaben: `%LOCALAPPDATA%\PdmWE\InventorSpike\` (`exports\`, `live\`, `watcher.log`, `schreibtest\`)

## Ergebnisse (09.11.2026)

### Umgebung
- Installiert: Inventor 2024 und **2025**. COM (`Inventor.Application`, `Inventor.ApprenticeServer`) ist auf **2025** registriert. Aktuelle Aufträge (25031, 25022) sind mit 2025 gespeichert, **2025 ist produktiv**.
- Interop-Assemblies 2024 (v28) und 2025 (v29) laufen beide unter .NET Framework. **In-Prozess-Add-ins für Inventor 2025 brauchen .NET 8** (vgl. MuM-Multitool: `_FW48` für ≤2024, `_NET80` für 2025). Deshalb läuft der Live-Test hier als externer Beobachter.

### Offline mit Apprentice (ohne Inventor-Lizenz)

| Test | Ergebnis |
|---|---|
| Datei öffnen, iProperties lesen | ✅ 25031 (3 Dokumente) komplett in ~0,3 s |
| Große Baugruppe | ✅ **25022 Übersicht.iam: 226 Dokumente, 295 Referenzen in ~3 s** inkl. SHA-256 aller Dateien |
| Referenzgraph Datei → Datei | ✅ inkl. relativem Pfad und „fehlt“-Kennung |
| Mengen je Baugruppe | ✅ aus den eingebauten Komponenten (z. B. 128 × DIN 125 – A 8,4), unterdrückte Komponenten erkannt |
| Strukturierte Stückliste (BOM-Ansicht) | ⚠️ klein ok (25031 mit Pos.-Nr.), bei 25022 **leer** (8 Zeilen ohne Inhalt). Apprentice berechnet die BOM nicht neu, wenn Referenzen fehlen. → **Die verbindliche Stückliste beim Speichern in Inventor lesen** (Add-in/Beobachter), offline nur Mengen aus den Komponenten. |
| iProperty schreiben (an Kopie) | ✅ in 3 Dokumente in 31 ms, nach Neuöffnen vorhanden |
| **Versionsverhalten beim Schreiben** | ✅ Eine **2024er-Datei bleibt 2024**, wenn nur iProperties geschrieben werden (`FlushToFile`). Das PDM kann Sachnummern schreiben, ohne Dateien ungewollt zu migrieren. |
| Referenz umbiegen (Copy Design) | ✅ `ReplaceReference` + `FileSaveAs` an der Kopie: Baugruppe zeigt danach auf das kopierte Bauteil |
| Original unverändert | ✅ per Hash-Vergleich geprüft |

### Was die echten Daten zeigen

- **Arbeitsweise:** ein Inventor-Projekt (`.ipj`) je Auftrag in `06_Zeichnungen`, Unterordner `01_Baugruppe`, `02_Bauteile`, `03_Normteile`, `05_Kundenzeichnungen`, Arbeitsbereich = Projektordner. In über 60 Projekten 2023–2026 ist **Inventor das Hauptsystem**.
- **Es gibt ein Nummernschema:** `Part Number` = `<Auftrag>_<lfd. Nr.>` (z. B. `25007_29` Futterblech). Eigene Teile in 25031 heißen `Blech_1000`/`Blech_1001` (Positionsnummer im Namen, wie in HiCAD). Nur 162 von 226 Dokumenten haben Dateiname = Part Number.
- **Schriftkopf-iProperties der Vorlage:** `BENENNUNG1–3` (Kunde / Projekt / Inhalt), `CAK_INDEX` (Änderungsindex, z. B. `005`), dazu `ET_*` / `AENDR*` in älteren Vorlagen. → Hier schreibt das PDM später Nummer und Index hinein.
- **Gemischte Dateiversionen** in einer Baugruppe: 2021, 2024, 2024.3, 2025.
- **Fremddaten:** CADENAS-/PARTcommunity-Teile (RUD, Würth) mit vielen eigenen iProperties, SolidWorks-Importe.
- **Mehrfachkopien:** Auftrag 25007 liegt fünfmal vor (`Aufträge`, `Konstruktion`, 3 × `Updates`). **25022 referenziert ein Normteil aus dem Ordner von 25007**, über einen 8.3-Kurzpfad (`WAGNER~1\AUFTRG~1\…`). Genau diese Abhängigkeiten zwischen Kopien verhindert ein PDM.
- **Fehlende Referenzen in 25022 (15 von 295):** 13 × Content-Center-Normteile aus dem Ordner `R2024`, die lokal nicht (mehr) existieren. Inventor erzeugt sie beim Öffnen neu, Apprentice nicht. 2 × die Würth-Einnietmutter aus dem Ordner von 25007 (s. o.).
- **OneDrive:** viele Projekte liegen nur in der Cloud. Ein Lesezugriff lädt sie herunter.

## Live-Test mit dem Ereignis-Beobachter: Ergebnisse (09.11.2026, automatisiert)

Ausgeführt mit `Run-LiveTest.ps1`: Inventor unsichtbar per COM gestartet, Beobachter angehängt, 25022 **nur geöffnet**,
Testkopie von 25031 geändert, gespeichert und unter neuem Namen gespeichert. **Bestand unverändert** (810 Dateien im Ordner 25022 per Prüfsumme verglichen).

| Test | Ergebnis |
|---|---|
| Inventor per COM starten | ✅ bereit nach **11,6 s** (unsichtbar) |
| Beobachter verbinden, Ereignisse anmelden | ✅ sofort, inkl. aktivem Projekt und Arbeitsbereich |
| **Referenzauflösung** (`OnFileResolution`) | ✅ **308 Ereignisse** beim Öffnen von 25022. Ein PDM kann hier fehlende Dateien aus dem Tresor bereitstellen. |
| Öffnen / Schließen (vorher/nachher) | ✅ inkl. `TopLevelFilename` |
| **Speichern (vorher/nachher)** | ✅ je gespeichertem Dokument. Der Kontext enthält `SaveFileName`. `geaendert=True` vorher, `False` nachher. |
| **Speichern unter erkennbar** | ✅ „vorher“ meldet `25031.iam`, „nachher“ `25031_SPEICHERNUNTER.iam`. Abgebrochene Teilschritte kommen als `[abgebrochen]`. |
| Export nach dem Speichern | ✅ iProperties, Hash und **strukturierte Stückliste aus Inventor** (Pos., Menge, BOM-Struktur, Part Number) in **94–223 ms** |
| Inventor beenden | ✅ `OnQuit` kommt, der Beobachter beendet sich selbst |
| Speichern-unter-**Dialog** | ➖ nicht getestet (Skript speichert ohne Dialog). Signatur belegt: Ein Add-in kann den Dialog ersetzen (`kEventHandled` + Dateiname). |

**Wichtige Befunde aus dem Live-Test:**

1. **Falsches aktives Projekt mischt Aufträge.** Aktiv war das Projekt von 25007. Beim Öffnen von **25022** lud Inventor `Kabelkanal_1.iam` und `Kabelkanal_2.iam` aus dem Ordner von **25007**. Apprentice hatte dieselben Dateien aus 25022 gelesen. Inventor löst über den Arbeitsbereich des *aktiven* Projekts auf. Wer einen Auftrag mit dem falschen Projekt öffnet, arbeitet unbemerkt mit Teilen eines anderen Auftrags. → Das PDM muss **Projekt bzw. Arbeitsbereich beim Öffnen setzen** oder einen festen gemeinsamen Arbeitsbereich verwenden (Konzept §4.1).
2. **Modale Meldungen trotz `SilentOperation`.** „Pfad zu lang“ (Würth-Einnietmutter über den 8.3-Kurzpfad) erschien als Dialog und hielt Inventor **12 Minuten** an, bis er bestätigt wurde. Das eigentliche Öffnen dauerte danach nur Sekunden. → Ein Job-Server mit Inventor braucht eine **Dialog-Überwachung** (Meldungen protokollieren und bestätigen). Für den Test habe ich zwei reine OK-Meldungen automatisch bestätigt.
3. **Beim Speichern der Baugruppe öffnet und speichert Inventor auch die Zeichnung `25031.idw` mit.** Vermutlich ist das eine iLogic-Regel der Vorlage oder ein Add-in (z. B. MuM Multitool), das den Schriftkopf aktualisiert. → Das PDM muss mit dieser Automatik zusammenspielen und zugehörige Zeichnungen mit einchecken. Zu klären: Welche Regel ist das?
4. **Stückliste 25022 bleibt leer, auch in Inventor** (0 Zeilen, obwohl die strukturierte Ansicht aktiv ist). Wahrscheinliche Ursache: Die Hauptbaugruppe `Übersicht.iam` ist als **„Gekauft“ (Purchased)** markiert. Bei 25031 kam die Stückliste vollständig. → Plausibilitätsprüfung im PDM: „Hauptbaugruppe als Kaufteil markiert“.

## Live-Test manuell (optional)

1. Inventor 2025 starten.
2. `bin\InventorSpikeWatcher.exe` starten (Doppelklick). Es öffnet sich ein Konsolenfenster, das sich mit Inventor verbindet.
3. Testschritte:

| # | Schritt | Erwartung | Ergebnis |
|---|---|---|---|
| L1 | Beobachter starten | `Verbunden mit Inventor 2025`, aktives Projekt, `Ereignisse angemeldet` | |
| L2 | Baugruppe **25022 Übersicht.iam** öffnen (nur ansehen, **nicht speichern**) | `Oeffnen [vorher/nachher]` und viele `Referenzaufloesung`-Zeilen. Zeigt, ob Inventor PDM-Add-ins die Auflösung überlassen würde. | |
| L3 | Im Beobachter-Fenster **E** drücken | Export mit **strukturierter Stückliste aus Inventor** (Vergleich zu Apprentice, wo sie leer war) | |
| L4 | Die **Testkopie** öffnen: `%LOCALAPPDATA%\PdmWE\InventorSpike\schreibtest\<Datum>\01_Baugruppe\25031.iam`, ein iProperty ändern, **Strg+S** | `Speichern [vorher] … [nachher]` für jedes gespeicherte Dokument, danach `Export nach Speichern OK` | |
| L5 | Testkopie: **Datei → Speichern unter** (in denselben Testordner) | `Speichern-unter-Dialog geoeffnet`, danach Speichern mit neuem Namen | |
| L6 | Dokumente schließen, Inventor beenden | `Schliessen …`, `Inventor wird beendet`, Beobachter endet | |

**Sicherheit:** Der Beobachter beantwortet alle Ereignisse mit „nicht behandelt“. Inventor verhält sich also exakt wie ohne ihn. Er speichert, verändert und blockiert nichts. Exporte und Hashes laufen erst, nachdem Inventor das Ereignis abgeschlossen hat.

## Bauen

```powershell
powershell -ExecutionPolicy Bypass -File .\build-watcher.ps1
```

`Json.cs` wird aus dem HiCAD-Spike mitbenutzt (später: gemeinsame Bibliothek `Pdm.Client.Core`).
Der Code nutzt bewusst nur C#-5-Syntax (Compiler des .NET Frameworks).

## Noch offen

- **Add-in in Inventor (in-process):** für das spätere Produkt nötig (Ribbon, eigene Öffnen-/Speichern-Dialoge, `OnFileResolution` übernehmen). Inventor 2025 → **.NET 8 SDK erforderlich**. Der Beobachter belegt die Ereignisse vorab ohne SDK.
- Verhalten von `ReplaceReference` + `FileSaveAs` bei **2024er**-Baugruppen (Migration auf 2025?). Getestet ist nur 2025.
- Content Center: Normteile aus `R2024` vs. `R2025`. Wie soll das PDM Normteile verwalten (als Bibliothek, nicht je Auftrag)?
- Ordner `Workspaces\Arbeitsbereich` in einigen Projekten deutet auf frühere Autodesk-Vault-Nutzung oder Vault-Exporte hin. Klären.
