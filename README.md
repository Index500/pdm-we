# PDM W+E

Eigenes Produktdatenmanagement (PDM) für HiCAD und Autodesk Inventor. Funktionsumfang orientiert an ISD HELiOS.

## Inhalt

| Pfad | Inhalt |
|---|---|
| [PDM-Konzept.md](PDM-Konzept.md) | Konzept & Entwicklungsplan: Qualitätskriterien, Architektur, Datenmodell, CAD-Integration, Roadmap, Risiken |
| [src/HiCad.PdmSpike](src/HiCad.PdmSpike/README.md) | Technischer Spike HiCAD 2026: .NET-Plugin (Ereignisse, Struktur/Attribute lesen und schreiben) inkl. Prüfprotokoll |
| [src/Inventor.PdmSpike](src/Inventor.PdmSpike/README.md) | Technischer Spike Inventor 2025: Apprentice offline (lesen/schreiben), COM-Ereignis-Beobachter, automatisierter Live-Test inkl. Prüfprotokoll |

## Stand (09.11.2026)

- Konzept v0.3
- **Beide CAD-Anbindungen technisch nachgewiesen** (HiCAD-Plugin, Inventor über Apprentice + COM-Ereignisse)
- Nächste Schritte: siehe [PDM-Konzept.md §11](PDM-Konzept.md)

## Bauen

Die Spikes nutzen bewusst nur den C#-Compiler des .NET Frameworks (kein SDK nötig):

```powershell
powershell -ExecutionPolicy Bypass -File src\HiCad.PdmSpike\build.ps1
powershell -ExecutionPolicy Bypass -File src\Inventor.PdmSpike\build-watcher.ps1
```

Voraussetzungen: HiCAD 2026 unter `C:\HiCAD`, Inventor 2025 unter `C:\Program Files\Autodesk\Inventor 2025`.
Build-Ausgaben (`bin/`) und CAD-Dateien sind per `.gitignore` ausgeschlossen.

> Hinweis: Konzept und Prüfprotokolle enthalten Auftragsnummern, Kundennamen und lokale Pfade. Vor dem Hochladen auf einen öffentlichen Server prüfen.
