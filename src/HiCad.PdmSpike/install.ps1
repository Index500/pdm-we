<#
.SYNOPSIS
  Installiert das Spike-Plugin in HiCAD: kopiert die DLL nach <HiCAD>\exe\Plugins
  und traegt sie in Plugins.config ein (vorher wird eine Sicherung angelegt).
  HiCAD muss dafuer beendet sein. Ggf. als Administrator ausfuehren.
#>
param(
    [string]$HiCadDir = 'C:\HiCAD'
)
$ErrorActionPreference = 'Stop'

$here       = Split-Path -Parent $MyInvocation.MyCommand.Path
$dll        = Join-Path $here 'bin\HiCad.PdmSpike.dll'
$pdb        = Join-Path $here 'bin\HiCad.PdmSpike.pdb'
$pluginsDir = Join-Path $HiCadDir 'exe\Plugins'
$config     = Join-Path $pluginsDir 'Plugins.config'
$backup     = "$config.vor-pdm-spike.bak"
$assembly   = 'HiCad.PdmSpike.dll'

if (-not (Test-Path $dll))    { throw "Plugin nicht gebaut. Bitte zuerst build.ps1 ausfuehren." }
if (-not (Test-Path $config)) { throw "Plugins.config nicht gefunden: $config" }

$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^HiCAD(\d{4})?$' }
if ($running) { throw "HiCAD laeuft noch (Prozess $($running[0].ProcessName)). Bitte HiCAD beenden und erneut ausfuehren." }

if (-not (Test-Path $backup)) {
    Copy-Item $config $backup
    Write-Host "Sicherung angelegt: $backup"
}

Copy-Item $dll -Destination $pluginsDir -Force
if (Test-Path $pdb) { Copy-Item $pdb -Destination $pluginsDir -Force }
Write-Host "Kopiert nach $pluginsDir"

# Zeilengenau bearbeiten, damit der Rest der ISD-Datei unveraendert bleibt.
$bytes   = [IO.File]::ReadAllBytes($config)
$hasBom  = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
$text    = [IO.File]::ReadAllText($config)
$pattern = '<Plugin\s+Assembly="' + [regex]::Escape($assembly) + '"[^>]*/>'
if ($text -match $pattern) {
    $text = [regex]::Replace($text, $pattern, '<Plugin Assembly="' + $assembly + '" Enabled="yes" />')
    Write-Host "Eintrag in Plugins.config war vorhanden und ist jetzt aktiviert."
} else {
    $idx = $text.LastIndexOf('</Plugins>')
    if ($idx -lt 0) { throw "Ungueltige Plugins.config: </Plugins> nicht gefunden." }
    $insert = "  <!-- PDM W+E: technischer Spike (entfernen mit uninstall.ps1) -->`r`n" +
              "  <Plugin Assembly=`"$assembly`" Enabled=`"yes`" />`r`n`r`n"
    $text = $text.Insert($idx, $insert)
    Write-Host "Eintrag in Plugins.config ergaenzt."
}
[void][xml]$text   # bricht ab, falls das Ergebnis kein gueltiges XML ist
[IO.File]::WriteAllText($config, $text, (New-Object System.Text.UTF8Encoding($hasBom)))

$log = Join-Path $env:LOCALAPPDATA 'PdmWE\HiCadSpike\spike.log'
Write-Host ""
Write-Host "Fertig. HiCAD starten und das Protokoll pruefen:"
Write-Host "  $log"
