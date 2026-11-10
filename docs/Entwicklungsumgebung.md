# Entwicklungsumgebung PDM W+E

Stand: 09.11.2026, eingerichtet und geprüft auf dem Rechner `WAGNER`.

## Werkzeuge

| Werkzeug | Version | Installation | Zweck |
|---|---|---|---|
| .NET SDK | 10.0.403 (LTS) | `winget install --id Microsoft.DotNet.SDK.10 --exact` | Server (ASP.NET Core), Client-Bibliothek, Add-ins |
| Visual Studio Community | 2026 (18.11), `C:\Program Files\Microsoft Visual Studio\18\Community` | `winget install --id Microsoft.VisualStudio.Community --exact --override "--wait --passive --norestart --add Microsoft.VisualStudio.Workload.ManagedDesktop --add Microsoft.VisualStudio.Workload.NetWeb --add Microsoft.Net.Component.4.8.TargetingPack --includeRecommended"` | WPF-Dialoge, Debuggen der Add-ins in HiCAD/Inventor |
| PostgreSQL | 17.9 | bereits vorhanden (Dienst `postgresql-x64-17`, Port 5432) | PDM-Datenbank |
| Git | 2.53 | bereits vorhanden | Versionsverwaltung, Remote: `github.com/Index500/pdm-we` (privat) |
| HiCAD | 2026 (31.2.1) | `C:\HiCAD` | API: `C:\HiCAD\exe\API` |
| Inventor | 2025 (produktiv), 2024 | `C:\Program Files\Autodesk\Inventor 2025` | Interop: `Bin\Public Assemblies\Autodesk.Inventor.Interop.dll` |

> **Lizenz Visual Studio Community:** Für Organisationen nur zulässig, wenn sie keine „Enterprise“ sind (unter 250 PCs und unter 1 Mio. USD Jahresumsatz) und höchstens 5 Personen es gleichzeitig nutzen. Bei Wachstum auf Professional wechseln.

## Einrichtungsschritte, die nicht offensichtlich sind

1. **NuGet-Paketquelle fehlte.** Die Benutzer-Konfiguration `%APPDATA%\NuGet\NuGet.Config` existierte, enthielt aber keine Quelle. Dadurch schlägt jede Paketwiederherstellung sofort mit `NU1100` fehl. Behoben mit:
   ```powershell
   dotnet nuget add source https://api.nuget.org/v3/index.json --name nuget.org
   ```
   Sicherung der alten Datei: `NuGet.Config.vor-pdm-setup.bak`.
2. **PostgreSQL wird bereits von einer anderen Anwendung genutzt** (Node.js-Prozess mit vielen Verbindungen, vermutlich das eigene ERP). → Das PDM bekommt eine **eigene Datenbank und einen eigenen Benutzer** und ändert nichts an bestehenden Datenbanken oder an `postgresql.conf`.

## Multi-Targeting HiCAD + Inventor (geprüft)

Eine Bibliothek, zwei Ziele. Mit SDK 10 baut sie fehlerfrei gegen die echten CAD-APIs:

```xml
<TargetFrameworks>net48;net8.0-windows</TargetFrameworks>
<UseWPF>true</UseWPF>
<PlatformTarget>x64</PlatformTarget>
<LangVersion>latest</LangVersion>
```

- `net48` → HiCAD 2026 (Referenzen aus `C:\HiCAD\exe\API`, `<Private>false</Private>`, HiCAD lädt sie selbst)
- `net8.0-windows` → Inventor 2025 (Referenz `Autodesk.Inventor.Interop.dll`, `<Private>false</Private>`)
- CAD-spezifischer Code per `#if NETFRAMEWORK` oder besser in getrennten Add-in-Projekten

**Stolpersteine aus dem Test:**
- Moderne C#-Features (`record`, `init`) brauchen unter `net48` Polyfills (`IsExternalInit`). → Paket **PolySharp** verwenden.
- **`ISD.Plugin.IPlugin` erbt von `IDisposable`.** Jedes HiCAD-Plugin braucht `Dispose()`.
- Die .NET-Framework-Referenzassemblies kommen automatisch per NuGet (`Microsoft.NETFramework.ReferenceAssemblies`), kein Developer Pack nötig. Voraussetzung ist eine funktionierende NuGet-Quelle (s. o.).

## Server lokal starten

```powershell
dotnet run --project src/Pdm.Server --launch-profile http     # http://localhost:5190 (5189 = installierter Dienst)
```

- **Entwicklungsmodus** (`appsettings.Development.json`): SQLite-Datei und Tresor unter `%LOCALAPPDATA%\PdmWE\dev`. Kein Datenbankserver nötig. Zum Zurücksetzen den Ordner löschen.
- **Anmeldung:** Windows-Anmeldung (Negotiate). Clients senden die Anmeldung des aktuellen Benutzers mit (`UseDefaultCredentials`, `PdmClient.CreateWithWindowsLogin`). Ohne Anmeldung antwortet der Server mit 401.
- **Tests:** `dotnet test PdmWE.slnx`. Jede Testklasse startet den Server im Speicher mit eigener SQLite-Datei, eigenem Tresor und Test-Anmeldung über den Header `X-Test-User`. Negotiate funktioniert nur auf Kestrel, deshalb gilt in der Umgebung `Testing` das Test-Schema.
- **Migrationen (PostgreSQL):** `dotnet ef migrations add <Name> --project src/Pdm.Server --output-dir Data/Migrations` (Tool per `dotnet tool restore`). Im Betrieb migriert der Server beim Start (`Pdm:Database:MigrateOnStartup`).

## Datenbank für das PDM anlegen (macht der Administrator mit eigenem Passwort)

```sql
-- in psql als postgres-Superuser:
CREATE ROLE pdm_app LOGIN PASSWORD '<sicheres Passwort>';
CREATE DATABASE pdm_we OWNER pdm_app ENCODING 'UTF8';
```

Das Passwort gehört in die Benutzer-Geheimnisse der Entwicklung (`dotnet user-secrets`), **nicht** ins Repository.
