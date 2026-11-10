# PDM W+E – Konzept & Entwicklungsplan

**Stand:** 09.11.2026 · **Status:** Entwurf v0.3 (HiCAD- und Inventor-Spike eingearbeitet) · **Ziel:** Eigenes PDM-System (Funktionsumfang orientiert an ISD HELiOS) mit Integration von **HiCAD** und **Autodesk Inventor**

---

## 0. Kurzfassung

- Ein PDM-System ist im Kern ein **Tresor für CAD-Daten mit Gedächtnis**. Es sorgt dafür, dass es zu jedem Teil genau eine gültige Wahrheit gibt, jeder Stand reproduzierbar bleibt und niemand versehentlich etwas überschreibt.
- Der schwierigste Teil ist **nicht** Datenbank oder Oberfläche, sondern die **CAD-Integration**, also Dateireferenzen, Speichern/Öffnen-Abläufe und Attribut-Synchronisation.
- **Inventor ist das Hauptsystem** (über 60 Projekte 2023–2026, produktiv Inventor 2025) **und technisch nachgewiesen gut anbindbar** (Spike 09.11.2026, §7.2): Offline-Lesen und -Schreiben ohne Inventor-Lizenz über Apprentice, Live-Ereignisse für Öffnen, Speichern, Speichern unter, Referenzauflösung und Beenden, Stückliste aus Inventor in unter 0,25 s. Die Live-Tests zeigten außerdem zwei echte Datenrisiken von heute: Aufträge vermischen sich über das falsche aktive Projekt, und Kopien eines Auftrags verweisen aufeinander.
- **HiCAD war das größte Projektrisiko, der technische Spike ist am 09.11.2026 bestanden** (Details §7.3). Ein eigenes .NET-Plugin läuft in HiCAD 2026 mit der vorhandenen Lizenz, liest Teilestruktur und alle Attribute, schreibt Attribute dauerhaft ins Modell und erkennt Speichern und Speichern unter. Offen sind nur Randthemen: Ribbon, Hintergrundbetrieb, Lizenzen für weitere Plätze und Server.
- Empfohlener Stack: **durchgängig .NET (C#)**, weil beide CAD-APIs .NET/COM sprechen und so Server, Client und Add-ins eine gemeinsame Codebasis teilen. Dazu PostgreSQL und ein unveränderlicher Dateispeicher.
- Realistischer Rahmen: **12–18 Monate mit 2–3 Entwickler:innen** bis zum produktiven Pilotbetrieb eines bewusst schlanken Systems. HELiOS-Vollumfang ist ein Mehrjahresprojekt.

---

## 1. Was macht ein gutes PDM-System aus?

| # | Eigenschaft | Woran man es in der Praxis merkt |
|---|---|---|
| 1 | **Single Source of Truth** | Keine Kopien wie „Welle_final_v3_neu.ipt“. Jedes Teil existiert genau einmal, alle arbeiten auf demselben Stand. |
| 2 | **Lückenlose Versionierung & Reproduzierbarkeit** | Der Stand „Baugruppe X, ausgeliefert am 12.03.“ lässt sich jederzeit bitgenau wiederherstellen, inkl. aller Unterteile in genau der damaligen Version. |
| 3 | **Referenzintegrität** | Baugruppen gehen nie „kaputt“. Umbenennen, Kopieren und Ersetzen aktualisieren alle Referenzen. *Verwendungsnachweis* („Wo ist dieses Teil verbaut?“) funktioniert sofort. |
| 4 | **Nahtlose CAD-Integration** | Konstrukteur:innen arbeiten im CAD, nicht im PDM. Öffnen, Speichern und Einchecken passieren im gewohnten Ablauf. Schriftfeld-Attribute kommen automatisch aus dem PDM. |
| 5 | **Saubere Trennung Artikel ↔ Dokument** | Der *Artikel* (Sachnummer, was gefertigt/gekauft wird) ist etwas anderes als das *Dokument* (3D-Modell, Zeichnung, PDF). Ein Artikel kann mehrere Dokumente haben, auch aus verschiedenen CAD-Systemen. |
| 6 | **Nachvollziehbares Freigabe- & Änderungswesen** | Status (In Arbeit → Prüfung → Freigegeben), Index A/B/C, wer hat wann was freigegeben, revisionssicheres Protokoll (ISO 9001, Kundenaudits). Freigegebenes ist schreibgeschützt. |
| 7 | **Finden & Wiederverwenden** | Schnelle Suche über Sachnummer, Benennung, Attribute, Klassifikation und Vorschaubild. Wer ein Teil in 10 Sekunden findet, konstruiert es nicht neu. |
| 8 | **Stücklisten & ERP-Anbindung** | Die Stückliste kommt aus der CAD-Struktur, wird im PDM gepflegt und sauber ans ERP übergeben, ohne Abtippen. |
| 9 | **Sicherheit & Robustheit** | Kein Datenverlust, auch bei Netzabbruch mitten im Einchecken (transaktional: alles oder nichts). Rechte je Rolle/Status. Getestete Backups. |
| 10 | **Performance** | Große Baugruppen öffnen und einchecken in Sekunden statt Minuten: lokaler Cache, nur geänderte Dateien übertragen. |
| 11 | **Automatisierte Ableitungen** | PDF, DXF, STEP und NC-Daten entstehen automatisch bei Freigabe, nicht manuell. |
| 12 | **Konfigurierbarkeit** | Neue Attribute, Masken, Nummernkreise und Workflows ohne Programmierung. |
| 13 | **Akzeptanz** | Das wichtigste Kriterium. Ein PDM, das umständlich ist, wird umgangen (Dateien „mal eben“ lokal), und dann ist es wertlos. |

**Leitsatz:** *Lieber wenige Funktionen, die zu 100 % zuverlässig sind, als viele, die manchmal Daten beschädigen.* Vertrauen in die Daten ist das eigentliche Produkt.

---

## 2. Messlatte HELiOS: Was übernehmen wir wann?

| Funktionsbereich (HELiOS) | MVP | Später | Bemerkung |
|---|:-:|:-:|---|
| Tresor, Check-in/-out, Versionierung | ✅ | | Kern |
| Artikelstamm + Dokumentstamm, Nummernkreise | ✅ | | Kern |
| CAD-Integration Inventor | ✅ | | |
| CAD-Integration HiCAD | ✅ | | technisch nachgewiesen (Spike §7.3) |
| Suche, Vorschaubilder | ✅ | | |
| Status/Freigabe (einfacher Workflow), Index | ✅ | | |
| Stückliste aus CAD, Export (CSV/Excel) | ✅ | | |
| Verwendungsnachweis | ✅ | | ergibt sich aus Referenzen |
| Rechte (Rollen × Status) | ✅ | | |
| Automatische Ableitungen (PDF/STEP/DXF) | | ✅ | Job-Server |
| Formales Änderungswesen (Änderungsantrag/-auftrag) | | ✅ | |
| ERP-Schnittstelle (Artikel, Stückliste, Dokumente) | | ✅ | je nach ERP |
| Projekt-/Auftragsstruktur | | ✅ | |
| Klassifikation, Normteil-Management | | ✅ | |
| Web-Client / Viewer für Nicht-CAD-Nutzer | | ✅ | Fertigung, Einkauf |
| Weitere CAD-Systeme / ECAD (EPLAN etc.) | | ✅ | Architektur offen halten |
| Branchenspezifisches (Stahlbau: DSTV-NC etc.) | | ✅ | als Ableitungen |
| Multi-Standort-Replikation | | ✅ | nur bei Bedarf |

---

## 3. Make or Buy: ehrliche Einordnung

HELiOS selbst kann HiCAD *und* Inventor. Auch Autodesk Vault (stark bei Inventor) und andere Mittelstands-PDM-Systeme sind Alternativen. Eine Eigenentwicklung lohnt sich, wenn mindestens einer dieser Punkte zutrifft:

- Prozesse/Anforderungen passen schlecht zu Standardprodukten (und Customizing wäre teuer),
- Lizenz- und Wartungskosten über 5–10 Jahre übersteigen die Eigenentwicklung,
- volle Kontrolle über Daten, Erweiterbarkeit und Integrationen (ERP, Fertigung) ist strategisch gewollt,
- es gibt dauerhaft Entwicklerkapazität **für Betrieb und Wartung**, nicht nur für den Bau.

**Empfehlung:** In Phase 0 eine kurze, nüchterne Make-or-Buy-Bewertung mit Zahlen erstellen (Lizenzkosten HELiOS/Vault vs. Personalkosten Eigenentwicklung + Wartung). Die technische Voraussetzung, ein positiver HiCAD-Spike, ist seit 09.11.2026 erfüllt. Die Entscheidung hängt jetzt an Kosten, Kapazität und Prozessen, nicht mehr an der Machbarkeit.

---

## 4. Zielarchitektur

```
┌──────────────────────────── Arbeitsplatz (Windows) ─────────────────────────────┐
│                                                                                 │
│  ┌──────────────┐   ┌──────────────┐   ┌──────────────────────────────────┐     │
│  │  Inventor    │   │   HiCAD      │   │  PDM-Explorer (WPF)              │     │
│  │  + PDM-Add-in│   │  + PDM-Add-in│   │  Suche, Struktur, Freigabe, ...  │     │
│  └──────┬───────┘   └──────┬───────┘   └───────────────┬──────────────────┘     │
│         └──────────────────┼───────────────────────────┘                        │
│                  ┌─────────▼──────────┐                                         │
│                  │  PDM.Client.Core   │  API-Client, Arbeitsbereich,            │
│                  │  (gemeinsame Lib)  │  Check-in-Logik, lokale Zustands-DB     │
│                  └─────────┬──────────┘  (SQLite), Dialoge                      │
│                            │       Lokaler Arbeitsbereich  C:\PDM\Work\...      │
└────────────────────────────┼────────────────────────────────────────────────────┘
                             │ HTTPS / REST (+ SignalR für Benachrichtigungen)
┌────────────────────────────▼──────────────── Server ────────────────────────────┐
│  ┌───────────────────────────────┐   ┌───────────────────┐   ┌───────────────┐  │
│  │  PDM-Server (ASP.NET Core)    │──▶│  PostgreSQL       │   │ Dateitresor   │  │
│  │  Auth, Rechte, Datenmodell,   │   │  Metadaten,       │   │ (NAS/Disk,    │  │
│  │  Workflows, Nummernkreise,    │──▶│  Struktur,        │   │ content-      │  │
│  │  Audit-Log, Such-API          │   │  Historie, Audit  │   │ addressed)    │  │
│  └──────────────┬────────────────┘   └───────────────────┘   └───────▲───────┘  │
│                 │ Job-Queue                                          │          │
│  ┌──────────────▼────────────────────────────────────────────────────┴──────┐  │
│  │  Job-Worker (Windows-Dienst, auf Rechner mit CAD-Installation)            │  │
│  │  Vorschaubilder, PDF/DXF/STEP, Referenz-Updates (Inventor Apprentice),    │  │
│  │  HiCAD-Batch-Ableitungen, ERP-Export                                      │  │
│  └───────────────────────────────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────────────────────────┘
                    ▲
                    │ REST / Dateiexport
              ┌─────┴─────┐
              │    ERP    │
              └───────────┘
```

### 4.1 Wichtige Architekturentscheidungen

1. **Unveränderlicher Dateitresor (content-addressed):** Jede Dateiversion wird unter ihrem SHA-256-Hash abgelegt und **nie überschrieben**. Das bringt Deduplizierung, einfache Integritätsprüfung und schließt Datenverlust durch Überschreiben aus. Die Datenbank kennt die Zuordnung *Dokumentversion → Hash*.
2. **Transaktionales Einchecken:** Erst werden alle Dateien hochgeladen (nur unbekannte Hashes), dann folgt *eine* DB-Transaktion, die alle Versionen, Referenzen und Stücklisten anlegt. Bricht etwas ab, bleibt der alte Stand vollständig gültig.
3. **Fester lokaler Arbeitsbereich:** Alle Nutzer:innen arbeiten unter demselben lokalen Pfad (z. B. `C:\PDM\Work`), gespiegelt zur Tresorstruktur. So bleiben relative CAD-Referenzen auf jedem Rechner gültig (bei Inventor: eine einzige `.ipj`-Projektdatei für alle).
4. **Dateiname = Dokumentnummer** (z. B. `100234.ipt`): Umbenennungen, der häufigste Grund für kaputte Referenzen, werden überflüssig. Die sprechende Benennung lebt als Attribut im PDM.
5. **Gemeinsame Client-Bibliothek:** Check-in-Logik, Arbeitsbereichsverwaltung und Dialoge werden **einmal** gebaut und von beiden CAD-Add-ins sowie dem Explorer genutzt. Die CAD-spezifischen Add-ins sind nur dünne Adapter.
6. **CAD-Adapter-Schnittstelle:** Intern gibt es ein Interface wie `ICadAdapter` (Referenzen lesen, Attribute lesen/schreiben, Stückliste lesen, Dokument speichern/schließen). Ein drittes CAD-System bedeutet dann nur einen weiteren Adapter.
7. **Auslieferung als Windows-Programm:** Ein Setup (`.exe`) installiert Server (als Windows-Dienst), Explorer, Job-Worker und CAD-Add-ins auf Windows-Rechnern, ohne Linux, Docker oder vorinstalliertes .NET. Für ein kleines Team läuft alles auf einem Rechner. Details: [Erweiterungsplan §9](docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md#9-auslieferung-installation-als-windows-programm).

### 4.2 Technologie-Stack (Vorschlag)

| Baustein | Technologie | Begründung |
|---|---|---|
| Server-API | ASP.NET Core, .NET 10 (LTS) | gleiche Sprache wie Add-ins, ausgereift, performant |
| Datenbank | PostgreSQL (alternativ MS SQL Server, falls IT-Standard) | robust, kostenlos, JSONB für konfigurierbare Attribute, Volltextsuche |
| Datenzugriff | Entity Framework Core + gezielt SQL | Produktivität, Migrationen |
| Dateitresor | Dateisystem/NAS, optional S3-kompatibel (MinIO) | einfach zu sichern, skalierbar |
| Job-Queue | Hangfire oder eigene Queue in PostgreSQL | wenig Infrastruktur |
| Authentifizierung | Windows-Anmeldung/Active Directory bzw. Entra ID (OIDC) | kein eigenes Passwortmanagement |
| Desktop-Client & Dialoge | WPF | läuft in Inventor *und* HiCAD als Dialog, Windows-only ist hier kein Nachteil |
| Inventor-Add-in | C#, Inventor .NET API (ab Inventor 2025: .NET 8) | |
| HiCAD-Add-in | C#, HiCAD API, **.NET Framework 4.x (x64)** | im Spike belegt |
| Web-Client (später) | Blazor oder React | Fertigung, Einkauf, Vertrieb |
| Logging/Monitoring | Serilog + OpenTelemetry | Fehleranalyse beim Anwender |
| Installation | Setup-`.exe` (WiX Toolset, MSI), Programme .NET self-contained, Server als Windows-Dienst | Installation auf jedem Windows-Rechner ohne Vorarbeiten, sauberes Update |
| Tests/CI | xUnit, Testdatensätze mit echten CAD-Dateien, CI-Pipeline | Referenzintegrität automatisiert prüfen |

> ⚠️ **Belegt:** HiCAD 2026 läuft auf .NET Framework 4.x, Inventor ab 2025 auf .NET 8 (installiert sind Inventor 2024 und 2025). Die Client-Core-Bibliothek braucht daher **Multi-Targeting `net48` + `net8.0-windows`**, oder sie wird als `netstandard2.0` gebaut und die WPF-Dialoge je Ziel getrennt.
>
> ✅ **Entwicklungsumgebung eingerichtet (09.11.2026):** .NET SDK 10.0.403, Visual Studio Community 2026, PostgreSQL 17.9. Multi-Targeting `net48` + `net8.0-windows` gegen die echten HiCAD- und Inventor-APIs geprüft. Details: [docs/Entwicklungsumgebung.md](docs/Entwicklungsumgebung.md).

---

## 5. Datenmodell

### 5.1 Kernobjekte

```
Artikel (Item)                         Dokument
──────────────                         ─────────
Sachnummer (eindeutig)                 Dokumentnummer
Benennung 1/2                          Typ: 3D-Modell | Zeichnung | Ableitung | Sonstiges
Artikelart: Eigenfertigung | Kaufteil  CAD-System: Inventor | HiCAD | –
   | Normteil | Baugruppe | Halbzeug   Status, Index
Werkstoff, Gewicht, Einheit                 │ 1:n
Status, Index (A, B, C …)              Dokumentversion
Attribute (JSONB, konfigurierbar)      ────────────────
                                       Versionsnr. (1..n), Hash, Größe,
                                       Ersteller, Zeitpunkt, Kommentar
```

### 5.2 Beziehungen

| Beziehung | Bedeutung |
|---|---|
| Artikel ⟷ Dokument (n:m, ein „Hauptdokument“) | „Dieses Modell/diese Zeichnung beschreibt diesen Artikel“ |
| Artikel → Artikel (Stücklistenposition: Menge, Pos.-Nr., Einheit) | Produktstruktur (eBOM) |
| Dokumentversion → Dokumentversion (CAD-Referenz inkl. gespeichertem Pfad) | exakter Referenzbaum *wie gespeichert*, Basis für Reproduzierbarkeit & Verwendungsnachweis |
| Dokument → Dokument („abgeleitet von“) | PDF aus Zeichnung, STEP aus Modell |

### 5.3 Version vs. Index: unbedingt sauber trennen

- **Version** = jeder Check-in (technisch, fortlaufend 1, 2, 3 …). Nur intern relevant.
- **Index/Revision** = fachlich freigegebener Stand (A, B, C …). Steht im Schriftfeld, geht ans ERP und an Kunden.
- Freigegebener Index ist **schreibgeschützt**. Änderung = neuer Index, der wieder „In Arbeit“ beginnt.

### 5.4 Lebenszyklus (Start-Workflow)

```
 In Arbeit ──▶ In Prüfung ──▶ Freigegeben ──▶ Ungültig/Archiviert
     ▲             │               │
     └──(Zurück)───┘               └──(Änderung: neuer Index)──▶ In Arbeit
```

Regeln (Beispiele): Eine Baugruppe darf nur freigegeben werden, wenn alle Unterteile freigegeben sind oder mitfreigegeben werden. Modell und Zeichnung werden gemeinsam freigegeben. Prüfer ≠ Ersteller (Vier-Augen-Prinzip, optional).

### 5.5 Querschnitt

Benutzer, Gruppen, Rollen · Rechte je Rolle × Status × Objekttyp · Nummernkreise · Attributdefinitionen · **Audit-Log (nur anhängen, nie ändern)** · Sperren (Check-out)

---

## 6. Kernabläufe

**Check-out (Bearbeiten):** Sperre setzen → aktuelle Version + alle Referenzen in den Arbeitsbereich laden (nur was lokal fehlt/veraltet ist) → Datei beschreibbar machen.

**Check-in (Speichern ins PDM):**
1. Add-in ermittelt den Referenzbaum des aktiven Dokuments.
2. Lokale Zustands-DB + Hash-Vergleich: Was hat sich geändert?
3. Metadaten, Referenzen und Stückliste aus dem CAD lesen.
4. Upload nur neuer Inhalte → **eine** Server-Transaktion → neue Versionen.
5. Server stößt Jobs an (Vorschaubild, ggf. PDF).
6. Sperre freigeben oder behalten. Lokale Dateien schreibgeschützt.

**Neues Teil:** Nummer vom Server holen (vor dem ersten Speichern) → Datei mit Nummer als Namen speichern → Artikel + Dokument anlegen.

**Kopieren/Ableiten (Copy Design):** Baugruppe mit Auswahl, welche Teile neu nummeriert und welche weiterverwendet werden → neue Nummern → Referenzen umschreiben (bei Inventor serverseitig über Apprentice möglich).

**Verwendungsnachweis:** reine DB-Abfrage über die gespeicherten Referenzen, kein Öffnen von Dateien nötig.

---

## 7. CAD-Integration

### 7.1 Gemeinsames Muster

Jedes Add-in liefert:
- **Ribbon-Registerkarte „PDM“**: Öffnen aus PDM, Einchecken, Auschecken, Neu mit Nummer, Status/Freigabe, Verwendungsnachweis.
- **Ersetzen der Standard-Dialoge** Öffnen/Speichern unter durch PDM-Dialoge, damit niemand am PDM vorbei speichert.
- **Attribut-Mapping** (konfigurierbar): PDM-Attribut ⟷ CAD-Eigenschaft, Richtung (PDM→CAD, CAD→PDM, beidseitig).
- **Status-Anzeige**: Ist das Dokument aktuell, ausgecheckt, von wem gesperrt, freigegeben?

### 7.2 Autodesk Inventor (Risiko: gering, Spike am 09.11.2026 bestanden, Hauptsystem)

| Thema | Umsetzung |
|---|---|
| Add-in | .NET-Add-in (`ApplicationAddInServer`), Ribbon für Bauteil, Baugruppe, Zeichnung und Startumgebung |
| Ereignisse | `ApplicationEvents` (Öffnen, Speichern, Neu, Schließen), `FileUIEvents` (eigene Öffnen/Speichern-Dialoge) |
| **Referenzauflösung** | `FileAccessEvents.OnFileResolution`: Inventor erlaubt PDM-Add-ins ausdrücklich, die Auflösung von Referenzen zu übernehmen (z. B. fehlende Datei bei Bedarf aus dem Tresor laden) |
| Projektdatei | Eine zentrale `.ipj`, Arbeitsbereich = fester Pfad; Bibliotheken (Content Center) als schreibgeschützte Bibliothekspfade |
| Attribute | iProperties (Design Tracking: Bauteilnummer, Beschreibung, Revision, Material, Masse; benutzerdefinierte Eigenschaften) |
| Stückliste | `BOM`-Objekt der Baugruppe; BOM-Struktur (Normal/Gekauft/Phantom/Referenz) → Artikelart |
| Ohne Inventor-Lizenz | **Apprentice Server** (kostenlos): Referenzen + iProperties lesen/schreiben, Referenzen umschreiben (Copy Design/Umbenennen im Job-Server) |
| Ableitungen | PDF/DXF/STEP über Translator-Add-ins, braucht vollwertiges Inventor (Job-Server). **Lizenzbedingungen für unbeaufsichtigten Serverbetrieb mit Autodesk klären** |
| Sonderfälle (später) | iParts/iAssemblies, Modellzustände, abgeleitete Bauteile, Frame Generator, Content Center-Normteile |
| Versionen | Inventor-Dateien sind nicht abwärtskompatibel → alle Arbeitsplätze auf derselben Version; Jahresupdates als geplantes Projekt inkl. Add-in-Neukompilierung |

**Spike-Ergebnisse (09.11.2026)**, Details und Prüfprotokoll in [`src/Inventor.PdmSpike`](src/Inventor.PdmSpike/README.md):

| Thema | Ergebnis |
|---|---|
| Umgebung | Inventor 2024 + **2025 (produktiv)**. COM auf 2025 registriert. **In-Prozess-Add-ins für 2025 brauchen .NET 8**, deshalb liefen die Live-Tests über einen externen COM-Beobachter (.NET Framework). |
| Offline lesen (Apprentice) | ✅ 25022 Übersicht.iam: **226 Dokumente, 295 Referenzen in ~3 s** inkl. SHA-256. Referenzgraph, iProperties und Mengen je Baugruppe sind zuverlässig. ⚠️ Die BOM-Ansicht ist offline unzuverlässig (bei fehlenden Referenzen leer). |
| Offline schreiben (Apprentice, an Kopie) | ✅ iProperties in 31 ms. **2024er-Dateien bleiben 2024** (keine ungewollte Migration). ✅ `ReplaceReference` für Copy Design. |
| Live-Ereignisse (Beobachter) | ✅ Öffnen/Schließen, **Speichern vorher/nachher je Dokument** (Kontext `SaveFileName`), **Speichern unter erkennbar**, **`OnFileResolution` (308 Ereignisse beim Öffnen von 25022)**, Beenden |
| Stückliste live | ✅ aus Inventor nach dem Speichern in 94–223 ms (Pos., Menge, BOM-Struktur, Part Number) |
| Inventor per COM starten | ✅ 11,6 s, unsichtbar. Relevant für einen Job-Server. |

**Befunde aus den echten Daten, die das Konzept direkt betreffen:**
- **Auftragsbezogene Projekte:** eine `.ipj` je Auftrag in `06_Zeichnungen`, Arbeitsbereich = Projektordner, Unterordner `01_Baugruppe`, `02_Bauteile`, `03_Normteile`, `05_Kundenzeichnungen`.
- **Falsches aktives Projekt mischt Aufträge:** Beim Öffnen von 25022 lud Inventor Baugruppen aus dem Ordner von 25007, weil dessen Projekt aktiv war. → Das PDM **steuert Projekt/Arbeitsbereich beim Öffnen**. Bevorzugt ist ein fester gemeinsamer Arbeitsbereich (§4.1), mindestens aber das Prüfen und Setzen des Projekts.
- **Kopien verweisen aufeinander:** 25007 liegt fünfmal vor, 25022 referenziert ein Normteil im Ordner von 25007 über einen 8.3-Kurzpfad („Pfad zu lang“). → Mit dem PDM gibt es nur noch einen Tresor ohne Ordnerkopien. Bei der Migration Querverweise erkennen und auflösen.
- **Nummernschema existiert:** `Part Number` = `<Auftrag>_<lfd. Nr.>` (z. B. `25007_29`), Schriftkopf über iProperties `BENENNUNG1–3` und `CAK_INDEX` (Index). → Das PDM übernimmt diese Felder, statt neue einzuführen.
- **Automatik beim Speichern:** Beim Speichern der Baugruppe öffnet und speichert Inventor die Zeichnung mit (vermutlich eine iLogic-Regel oder das MuM-Multitool). → Das PDM muss damit zusammenspielen und zugehörige Zeichnungen mit einchecken.
- **Modale Meldungen trotz `SilentOperation`** (z. B. „Pfad zu lang“) blockieren automatisierte Inventor-Läufe. → Ein Job-Server braucht eine Dialog-Überwachung.
- **Content Center:** Normteile aus `R2024` fehlen lokal und werden beim Öffnen neu erzeugt. → Normteile zentral als Bibliothek verwalten, nicht je Auftrag.
- **Datenqualität:** Hauptbaugruppe von 25022 als „Gekauft“ markiert, dadurch ist die Stückliste leer. Gemischte Dateiversionen 2021–2025. → Plausibilitätsprüfungen beim Check-in.

### 7.3 HiCAD (Risiko: gering bis mittel, Spike am 09.11.2026 bestanden)

Grundlage: Spike-Plugin [`src/HiCad.PdmSpike`](src/HiCad.PdmSpike/README.md), getestet mit HiCAD 2026 (intern 31.2.1) und dem echten Auftrag 26001. Das ausführliche Prüfprotokoll steht in der README des Plugins.

**Technische Fakten (belegt):**
- **API lokal vollständig vorhanden:** 23 Assemblies `ISD.CAD.*` + XML-Doku in `C:\HiCAD\exe\API`, Klassenreferenz als CHM in `C:\HiCAD\docu\API`. Sie läuft mit der vorhandenen Lizenz.
- **Plugin-Mechanismus:** .NET-Framework-4.x-DLL, Eintrag in `C:\HiCAD\exe\Plugins\Plugins.config`, Klasse implementiert `ISD.Plugin.IPlugin`. Die Oberfläche ist ein WPF-Andockfenster (`UserInterface`) plus Menü (`UserMenu`). ISDs eigene Plugins (SmCost, MCP-Server) funktionieren genauso.
- **Zugriff auf HiCAD:** `GenericFactory<ScriptContext>.Create("UnconstrainedContext")`, wie in ISDs SmCost-Plugin. Mit der Arbeit erst nach dem `ReadyEvent` des Hosts beginnen.
- **Threading:** Plugin, Plugin-Fenster und HiCAD laufen auf **demselben UI-Thread**. API-Aufrufe sind dort sicher, aber jede längere Plugin-Aktion blockiert HiCAD. → Upload, Hashing großer Dateien und Serverkommunikation im Hintergrund ausführen, nur das Lesen und Schreiben der HiCAD-Daten auf dem UI-Thread.
- Der eingebaute PDM-Reiter und die `PDM*Extensions` der API sind fest an **HELiOS** gebunden (`GetHeliosSession`, `LinkToHeliosArticle` …). Unser PDM verknüpft über **eigene Attribute**.

**Ergebnis der Spike-Fragen:**

| # | Frage | Ergebnis |
|---|---|---|
| 1 | Eigene Oberfläche in HiCAD | ✅ Andockfenster und Menü. ❓ Eigene Ribbon-Registerkarte noch offen. |
| 2 | Ereignisse Öffnen/Speichern/Schließen | ✅ `BeginSceneSave → SceneSaved → EndSceneSave` (statisch auf `UnconstrainedContext`), dazu Ereignisse für referenzierte Teile und `Closing` (abbrechbar). **„Speichern unter“ ist erkennbar** (alter Name vorher, neuer Name nachher). ⚠️ Speichern ist **nicht** abbrechbar. ⚠️ **Es gibt kein Ereignis „Szene geöffnet“.** → Öffnen über eigenen Befehl „Öffnen aus PDM“ steuern, ergänzend die aktive Szene abfragen. |
| 3 | Struktur und Attribute lesen und schreiben | ✅ Teilestruktur (`MainNodes`/`SubNodes`), Typen (Baugruppe/Teil/Normteil), Positionsnummer, Stücklistenrelevanz und alle Attribute sind lesbar. `AttributeSet.SetValue` wirkt direkt, **geschriebene Attribute bleiben nach Speichern, Neustart und Neuöffnen erhalten.** 20 Knoten mit 476 Attributen in 3–50 ms. |
| 4 | Referenzierte Teile (.KRA) | ➖ API vorhanden (`PartReference.Location`, `VersionNumber`, `Exchange`), aber nicht getestet. In den vorhandenen Daten gibt es keine .KRA (s. u.). |
| 5 | Hintergrundbetrieb (Job-Server) | ❓ offen. Hinweise: `HiCAD.Task.App.exe`, `UnconstrainedContext.ExecuteTask(...)` |
| 6 | .NET, Lizenz | ✅ .NET Framework 4.x, x64, API-Assemblies 17.0.0.0. Läuft mit der vorhandenen Lizenz. ❓ Lizenz für weitere Plätze und Server klären. |
| 7 | Unterstützung durch ISD | ❓ offen (Gespräch nötig) |

**Was die echten Daten (Auftrag 26001) über die heutige Arbeitsweise zeigen:**
- **Eine Szene je Auftrag, alle Teile intern**, keine referenzierten .KRA. Die Werkstattzeichnungen sind Blätter **in** der Szene (Blattname = Positionsnummer). Abgelegt wird in OneDrive unter `Aufträge\<Jahr>\<Nr - Name>\06_Zeichnungen\<Nr>.SZA`.
- **Heute gibt es keine Sachnummer im Modell.** Die Positionsnummer (`%02`) ist nur innerhalb des Auftrags eindeutig, `$TN` enthält interne IDs oder Vorlagennamen. → Das PDM führt die Nummernvergabe ein und schreibt die Sachnummer als eigenes Attribut ins Teil.
- **Wichtige Attribute** (abgeleitet, in HiCAD zu bestätigen): `$BB` Bezeichnung, `%02` Position, `$05` Teileart, `§01` Gewicht [kg], `§20` Volumen, `§02–§04` Abmessungen, `TABLEID`/`ITEMID` Normteil-Katalogbezug. Der Werkstoff steht vermutlich in `PartProperties.Material`, noch nicht ausgelesen.
- **Datenqualität:** Die Kugellager waren nicht stücklistenrelevant (Pos. 0). → Plausibilitätsprüfungen beim Einchecken einplanen.

**Stufenweise Integration (angepasst an die belegte Arbeitsweise):**

| Stufe | Inhalt | Aufwand |
|---|---|---|
| 1 | **Szene (`.SZA`) = ein Dokument, interne Teile = Artikel.** Struktur + Attribute beim Speichern auslesen → Artikel + Stückliste im PDM. Sachnummer/Index ins Teil zurückschreiben. Zeichnungsblätter → PDF-Ableitungen. | mittel, **passt zur heutigen Arbeitsweise** |
| 2 | Referenzierte Teile (`.KRA`) als eigene, versionierte Dokumente (Wiederverwendung über Aufträge hinweg) | hoch, nur wenn Wiederverwendung gewünscht |
| 3 | Branchenspezifisch: Werkstattzeichnungen je Position, DSTV-NC/DXF als Ableitungen | mittel |

### 7.4 Multi-CAD-Zusammenspiel

- **Gemeinsamer Artikelstamm:** Ein Artikel kann ein HiCAD- *und* ein Inventor-Dokument haben, Sachnummern sind systemübergreifend eindeutig.
- **Austausch über neutrale Formate:** STEP als automatische Ableitung. Ein Inventor-Teil in einer HiCAD-Konstruktion wird als STEP eingefügt und bleibt mit demselben Artikel verknüpft. Bei neuer Version des Originals → Hinweis „Ableitung veraltet“.
- **Einheitliche Bedienung:** gleiche Dialoge, gleiche Begriffe, gleiche Abläufe in beiden CADs (dank gemeinsamer Client-Core-Bibliothek).

---

## 8. Roadmap

Annahme: 2–3 Entwickler:innen (C#/.NET), 1 fachliche:r Key-User:in aus der Konstruktion mit festem Zeitanteil.

| Phase | Dauer | Inhalt | Ergebnis / Abnahme |
|---|---|---|---|
| **0 – Klärung & Spikes** | 6–8 Wo. | Ist-Prozesse aufnehmen (Nummern, Freigabe, Ablage, ERP), Anforderungen priorisieren, Make-or-Buy mit Zahlen, ~~HiCAD-Spike~~ **✅ erledigt 09.11.2026** (§7.3), ~~Inventor-Spike~~ **✅ erledigt 09.11.2026** (§7.2), Kontakt zu ISD (Lizenzen, Ribbon, Hintergrundbetrieb) | Anforderungskatalog, Spike-Bericht, **Go/No-Go** |
| **1 – Kern & Tresor** (begonnen 09.11.2026: Server, Datenmodell, Tresor, transaktionaler Check-in, Versionen/Referenzen, Verwendungsnachweis, Sperren, Nummernkreise, Protokoll, Client-Bibliothek `net48`/`net8.0`, Freigabe-Workflow mit Index, Explorer (WPF), 24 E2E-Tests. Offen: Artikelstamm, Betrieb mit PostgreSQL, Rechte je Rolle) | 3 Mon. | Server, DB, Dateitresor, Auth/Rechte, Datenmodell, Nummernkreise, Audit-Log, PDM-Explorer (Suche, Ein-/Auschecken beliebiger Dateien, Versionen, Vorschau) | Dateien sicher versioniert, Backup/Restore getestet |
| **2 – Inventor-Integration** (Priorität 1: Hauptsystem) | 3 Mon. | Add-in (.NET 8), Arbeitsbereich + `.ipj` steuern, Check-in von Baugruppen mit Referenzbaum und Zeichnungen, iProperty-Mapping (`Part Number`, `BENENNUNG1–3`, `CAK_INDEX`), Neu mit Nummer, Stückliste, Verwendungsnachweis, Copy Design (Apprentice). Basis: Spike-Code. | Konstruktion kann in Inventor vollständig mit PDM arbeiten |
| **3 – HiCAD-Integration** | 2–3 Mon. | Stufe 1 (Szene = Dokument, interne Teile = Artikel), aufbauend auf dem Spike-Plugin. Stufe 2 nur bei Bedarf. | Konstruktion kann in HiCAD mit PDM arbeiten |
| **4 – Prozesse** | 3 Mon. | Freigabe-Workflow mit Index, Rechte je Status, Job-Server (PDF/STEP/DXF, Vorschaubilder), Stücklistenexport/ERP-Schnittstelle | Freigaben laufen im PDM, Ableitungen automatisch |
| **5 – Migration & Pilot** | 2–3 Mon. | Bestandsdaten-Import (Dateisystem/Alt-PDM: Nummern, Referenzen, Attribute bereinigen), Pilotgruppe, Schulung, Härtung | Pilot produktiv, Fehlerquote/Performance gemessen |
| **6 – Rollout & Ausbau** | laufend | Rollout, Änderungswesen formal, Web-Client/Viewer, Klassifikation, Normteile, weitere Schnittstellen | |

Phase 2 und 3 können bei 3 Entwickler:innen **parallel** laufen, weil die gemeinsame Core-Bibliothek aus Phase 1 die Basis bildet.

**→ Produktiver Pilot nach ca. 12–18 Monaten.** Danach dauerhaft mind. 1–1,5 Stellen für Wartung, CAD-Jahresupdates und Weiterentwicklung einplanen.

**Erweiterung (Plan vom 09.11.2026):** Zeichnungen, Ableitungen PDF/DWG/STEP mit Umlauf-Vermerk, Vorschau, Eigenschaften/Parameter im PDM (Inventor, HiCAD blattspezifisch), Projekte mit Feld-Mapping. Details, Etappen und offene Entscheidungen: [docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md](docs/Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md).

### MVP-Definition („produktiv nutzbar“)

Sicher speichern · versionieren · sperren · finden · Referenzen intakt halten · freigeben mit Index · Stückliste exportieren, und das **in beiden CAD-Systemen ohne Umweg über das Dateisystem**. Alles andere ist Ausbau.

---

## 9. Risiken

| Risiko | Wahrsch. | Auswirkung | Gegenmaßnahme |
|---|:-:|:-:|---|
| HiCAD-API reicht nicht / keine Unterstützung durch ISD | ~~mittel–hoch~~ **gering** (Spike bestanden) | hoch | Kernfunktionen belegt. Restpunkte (Ribbon, Hintergrundbetrieb, Lizenzen) mit ISD klären. API-Änderungen bei HiCAD-Updates über Testmatrix abfangen. |
| HiCAD blockiert während Plugin-Aktionen (gemeinsamer UI-Thread) | hoch, wenn nicht beachtet | mittel | Netzwerk/Upload/Hashing konsequent im Hintergrund, nur CAD-Zugriffe auf dem UI-Thread |
| Fehlende Sachnummern / uneinheitliche Altdaten (z. B. Kaufteile ohne Position) | hoch | mittel | Nummernvergabe im PDM, Plausibilitätsprüfung beim Check-in, Bereinigung bei Migration |
| Querverweise zwischen Auftragskopien, falsches aktives Inventor-Projekt (im Spike belegt) | hoch (heute) | hoch | PDM steuert Arbeitsbereich/Projekt, ein Tresor statt Ordnerkopien. Migration erkennt Querverweise und 8.3-Kurzpfade. |
| Blockierende Inventor-Dialoge bei Automatisierung (Job-Server) | mittel | mittel | Dialog-Überwachung mit Protokoll, Zeitlimits, Neustart der Inventor-Instanz |
| Bestehende Automatik (iLogic/MuM-Multitool) kollidiert mit PDM-Abläufen | mittel | mittel | Regeln inventarisieren, Reihenfolge beim Speichern testen, Zeichnungen mit einchecken |
| Datenverlust / zerstörte Referenzen | gering (bei sauberer Architektur) | sehr hoch | unveränderlicher Tresor, transaktionaler Check-in, automatisierte Tests mit echten Baugruppen, Restore-Übungen |
| Geringe Akzeptanz in der Konstruktion | mittel | hoch | Key-User ab Tag 1, Abläufe im CAD statt im PDM, frühe Pilotphase, Performance messen |
| Scope Creep („HELiOS komplett nachbauen“) | hoch | hoch | strikte MVP-Definition, Backlog-Priorisierung |
| Jährliche CAD-Updates brechen Add-ins | hoch | mittel | Adapter-Schicht, Testmatrix je CAD-Version, Update-Prozess |
| Lizenzfragen (Inventor/HiCAD auf Job-Server, API-Modul) | mittel | mittel | in Phase 0 schriftlich klären |
| Performance bei großen Baugruppen / WAN | mittel | mittel | lokaler Cache, nur Deltas übertragen, früh mit realen Datenmengen testen |
| Abhängigkeit von Einzelpersonen | mittel | hoch | mind. 2 Entwickler:innen mit Codekenntnis, Doku, Code-Reviews |
| Migration der Altdaten aufwendiger als gedacht | hoch | mittel | Datenanalyse in Phase 0, Bereinigung vorziehen |

---

## 10. Offene Fragen (für Phase 0)

1. Wie viele CAD-Arbeitsplätze (HiCAD / Inventor), wie viele weitere Nutzer (Fertigung, Einkauf …)? Ein oder mehrere Standorte?
2. ~~Welche HiCAD- und Inventor-Versionen sind im Einsatz? Ist die HiCAD-API bereits lizenziert?~~ **Geklärt:** HiCAD 2026 (31.2.1), API mit vorhandener Lizenz nutzbar. Inventor **2025 produktiv** (2024 zusätzlich installiert). *Noch offen:* HiCAD-API-Lizenz für weitere Plätze? Welche iLogic-Regeln/Add-ins laufen beim Speichern (Zeichnung wird mitgespeichert)? Gab es früher Autodesk Vault (Ordner `Workspaces\Arbeitsbereich`)?
3. Wo liegen die Daten heute und wie viele (Dateien, GB)? *Teilweise geklärt:* OneDrive, Struktur `Aufträge\<Jahr>\<Nr - Name>\06_Zeichnungen\<Nr>.SZA`, eine Szene je Auftrag. *Offen:* Datenmenge, Inventor-Ablage. HELiOS 2024–2026 ist installiert. Wird es genutzt?
4. Welches ERP-System, und was soll übergeben werden (Artikel, Stücklisten, Dokumente)?
5. Wie läuft heute Nummernvergabe, Freigabe und Änderung (Index im Schriftfeld)?
6. Branche/Schwerpunkt: Stahl- und Metallbau (dann HiCAD-Stahlbaufunktionen relevant) oder Maschinenbau?
7. Wer entwickelt (intern/extern), und wer betreibt das System langfristig?

---

## 11. Nächste konkrete Schritte

1. Offene Fragen (§10) beantworten.
2. ~~**HiCAD-Spike**~~ ✅ **erledigt 09.11.2026**: Plugin, Ereignisse, Lesen und Schreiben belegt (§7.3, [Prüfprotokoll](src/HiCad.PdmSpike/README.md)).
3. ~~**Inventor-Spike**~~ ✅ **erledigt 09.11.2026**: Offline (Apprentice) und live (COM-Beobachter) belegt (§7.2, [Prüfprotokoll](src/Inventor.PdmSpike/README.md)). Offen: echtes In-Prozess-Add-in (.NET 8), Speichern-unter-Dialog ersetzen.
4. HiCAD-Restpunkte: Werkstoff (`PartProperties.Material`) mit auslesen, Attributnamen in HiCAD bestätigen, Ribbon-Erweiterung und Hintergrundbetrieb prüfen.
5. Gespräch mit ISD: API-Lizenz für weitere Arbeitsplätze und einen Server, Unterstützung einer Fremd-PDM-Anbindung.
6. Entwicklungsumgebung einrichten: .NET SDK, Visual Studio/Rider, Git-Repository.
7. Make-or-Buy-Entscheidung auf Basis der Spike-Ergebnisse.
8. Danach: Solution-Struktur anlegen (`Pdm.Server`, `Pdm.Client.Core`, `Pdm.Explorer`, `Pdm.Inventor.AddIn`, `Pdm.HiCad.AddIn`, `Pdm.Jobs.Worker`, Tests).

---

### Quellen (Recherche 09.11.2026)

- ISD: [HELiOS – PDM](https://isdgroup.com/en/products/pdm-product-data-management) · [HELiOS Multi-CAD-Broschüre](https://www2.isdgroup.com/tl_files/isd/downloads/pdf/prospekte/de/HELiOS_MultiCAD/HELiOS-Multi-CAD-E-CAD-DE.pdf) · [Workflow-Funktionen in HiCAD](https://help.isdgroup.com/help/1033/2021/hicad/Subsystems/helioscah/Content/HeliosMenue/WorkflowFunktionen.htm) · [Dokumentenmanagement](https://isdgroup.com/en/products/dms-document-management/)
- HiCAD-API: [Automatisierung mit HiCAD (ISD, PDF, älter)](https://ww3.cad.de/foren/ubb/uploads/Stelzbock/Automatisierung_mit_HiCAD.pdf) · [CAD.de-Forum API-Programmierung](https://ww3.cad.de/foren/ubb/Forum20/HTML/000481.shtml) · [hicad-help.com API-Ideen](https://hicad-help.com/en/api-ideen/)
- Inventor-API: [Apprentice Server (Inventor 2026 API)](https://help.autodesk.com/cloudhelp/2026/ENU/Inventor-API/files/Apprentice_Overview.htm) · [Understanding File References](https://blog.autodesk.io/understanding-file-references/) · [ReplaceReference vs FileSaveAs vs OnFileResolution](https://blog.autodesk.io/replacereference-vs-filesaveas-vs-onfileresolution/) · [Inventor API Übersicht (APS)](https://aps.autodesk.com/developer/overview/inventor-api)
