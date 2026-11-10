<#
.SYNOPSIS
  Setzt das Passwort des PostgreSQL-Benutzers "postgres" neu, wenn es nicht mehr bekannt ist.

.DESCRIPTION
  Ablauf (alles lokal auf diesem Rechner, ohne Neustart von PostgreSQL):
    1. pg_hba.conf sichern
    2. Anmeldung NUR von diesem Rechner (127.0.0.1 und ::1) kurz ohne Passwort erlauben, Konfiguration neu laden
    3. Neues Passwort setzen - psql fragt es ab, es steht nirgends im Skript oder in einer Datei
    4. pg_hba.conf IMMER wieder auf den alten Stand zuruecksetzen (auch bei Fehlern), neu laden
    5. Anmeldung mit dem neuen Passwort pruefen

  Das ERP bleibt die ganze Zeit erreichbar (nur "neu laden", kein Neustart).
  Danach das neue Passwort sicher ablegen (z. B. KeePass) und im PDM-Setup eintragen.

.EXAMPLE
  In einer PowerShell "Als Administrator ausfuehren":
  powershell -ExecutionPolicy Bypass -File "C:\Users\...\PDM W+E\tools\PostgreSQL-Passwort-zuruecksetzen.ps1"
#>
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # Selbst mit Administratorrechten in einem neuen Fenster neu starten (Windows fragt nach)
    Write-Host 'Starte mit Administratorrechten neu (Windows fragt gleich nach) ...'
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    return
}

# ---- PostgreSQL-Dienst, Datenordner und Programme finden
$svc = Get-CimInstance Win32_Service -Filter "Name LIKE 'postgresql%'" | Select-Object -First 1
if (-not $svc) { throw 'Kein PostgreSQL-Dienst gefunden.' }
if ($svc.PathName -notmatch '-D\s+"([^"]+)"') { throw "Datenordner nicht erkennbar: $($svc.PathName)" }
$data = $Matches[1]
$bin = Split-Path -Parent (($svc.PathName -split '"')[1])
$hba = Join-Path $data 'pg_hba.conf'
$pgctl = Join-Path $bin 'pg_ctl.exe'
$psql = Join-Path $bin 'psql.exe'
Write-Host "PostgreSQL-Dienst: $($svc.Name) ($($svc.State))"
Write-Host "Datenordner:       $data"
if ($svc.State -ne 'Running') { throw 'Der PostgreSQL-Dienst laeuft nicht.' }

function Reload-Postgres {
    & $pgctl reload -D $data 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) {
        # Notfalls Dienst neu starten (das ERP ist dann wenige Sekunden nicht erreichbar)
        Write-Host 'Neu laden nicht moeglich, starte den PostgreSQL-Dienst neu ...' -ForegroundColor Yellow
        Restart-Service -Name $svc.Name -Force
    }
    Start-Sleep -Seconds 2
}

# ---- 1. Sichern
$original = [IO.File]::ReadAllBytes($hba)
$backup = "$hba.vor-passwort-" + (Get-Date -Format 'yyyyMMdd-HHmmss')
[IO.File]::WriteAllBytes($backup, $original)
Write-Host "Sicherung:         $backup"

try {
    # ---- 2. Nur die lokalen Zeilen "host all all 127.0.0.1/32 | ::1/128" voruebergehend auf trust
    $text = [Text.Encoding]::UTF8.GetString($original)
    $pattern = '(?m)^(host\s+all\s+all\s+(127\.0\.0\.1/32|::1/128)\s+)(scram-sha-256|md5|password)'
    if (-not [Regex]::IsMatch($text, $pattern)) { throw 'Die lokalen Zeilen in pg_hba.conf haben nicht das erwartete Format. Nichts geaendert.' }
    $temporary = [Regex]::Replace($text, $pattern, '${1}trust')
    [IO.File]::WriteAllBytes($hba, [Text.Encoding]::UTF8.GetBytes($temporary))
    Reload-Postgres
    Write-Host ''
    Write-Host 'Lokale Anmeldung ohne Passwort ist jetzt fuer kurze Zeit erlaubt.' -ForegroundColor Yellow

    # ---- 3. Neues Passwort: psql fragt es zweimal ab
    Write-Host ''
    Write-Host 'Bitte jetzt das NEUE Passwort fuer "postgres" eingeben (zweimal):' -ForegroundColor Cyan
    & $psql -h 127.0.0.1 -U postgres -d postgres -w -c '\password postgres'
    if ($LASTEXITCODE -ne 0) { throw "Passwort konnte nicht gesetzt werden (psql Code $LASTEXITCODE)." }
    Write-Host 'Passwort gesetzt.' -ForegroundColor Green
}
finally {
    # ---- 4. Immer zuruecksetzen
    [IO.File]::WriteAllBytes($hba, $original)
    Reload-Postgres
    Write-Host 'pg_hba.conf ist wieder im Originalzustand, Anmeldung wieder nur mit Passwort.' -ForegroundColor Green
}

# ---- 5. Pruefen
Write-Host ''
Write-Host 'Pruefung: bitte das neue Passwort noch einmal eingeben.' -ForegroundColor Cyan
& $psql -h 127.0.0.1 -U postgres -d postgres -c 'select current_user, version();'
if ($LASTEXITCODE -eq 0) {
    Write-Host ''
    Write-Host 'Fertig. Neues Passwort sicher ablegen (z. B. KeePass) und im PDM-Setup eintragen.' -ForegroundColor Green
}
else {
    Write-Host 'Anmeldung mit dem neuen Passwort hat nicht geklappt. Skript erneut ausfuehren.' -ForegroundColor Red
}
Read-Host 'Eingabetaste zum Schliessen'
