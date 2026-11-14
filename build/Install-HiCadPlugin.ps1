<#
.SYNOPSIS
  Installiert das PDM-Plugin (src\Pdm.HiCad) in HiCAD: Dateien nach <HiCAD>\exe\Plugins\PdmWE, Eintrag in Plugins.config
  (LocationType="Path", RelativePath="PdmWE"). Vorher wird Plugins.config einmalig gesichert. HiCAD muss beendet sein.

.PARAMETER Source
  Ordner mit Pdm.HiCad.dll und Abhaengigkeiten (Standard: Release-Build des Projekts).

.PARAMETER Uninstall
  Eintrag deaktivieren und den Ordner PdmWE entfernen.
#>
param(
    [string]$HiCadDir = 'C:\HiCAD',
    [string]$Source = (Join-Path $PSScriptRoot '..\src\Pdm.HiCad\bin\Release\net48'),
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'

$pluginsDir = Join-Path $HiCadDir 'exe\Plugins'
$target     = Join-Path $pluginsDir 'PdmWE'
$config     = Join-Path $pluginsDir 'Plugins.config'
$backup     = "$config.vor-pdm-we.bak"
$assembly   = 'Pdm.HiCad.dll'

if (-not (Test-Path $config)) { throw "Plugins.config nicht gefunden: $config" }
$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^HiCAD(\d{4})?$' }
if ($running) { throw "HiCAD läuft noch. Bitte HiCAD beenden und erneut ausführen." }
if (-not (Test-Path $backup)) { Copy-Item $config $backup; Write-Host "Sicherung: $backup" }

$bytes  = [IO.File]::ReadAllBytes($config)
$hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
$text   = [IO.File]::ReadAllText($config)
$pattern = '<Plugin\s+Assembly="' + [regex]::Escape($assembly) + '"[^>]*/>'

if ($Uninstall) {
    $text = [regex]::Replace($text, $pattern, '<Plugin Assembly="' + $assembly + '" Enabled="no" LocationType="Path" RelativePath="PdmWE" />')
    [void][xml]$text
    [IO.File]::WriteAllText($config, $text, (New-Object System.Text.UTF8Encoding($hasBom)))
    if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    Write-Host "PDM-Plugin deaktiviert und entfernt."
    return
}

$src = (Resolve-Path $Source).Path
if (-not (Test-Path (Join-Path $src $assembly))) { throw "Plugin nicht gebaut: $src\$assembly" }
New-Item -ItemType Directory -Force $target | Out-Null
Get-ChildItem $src -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.config' } | Copy-Item -Destination $target -Force
Write-Host "Kopiert nach $target"

$entry = '<Plugin Assembly="' + $assembly + '" Enabled="yes" LocationType="Path" RelativePath="PdmWE" />'
if ($text -match $pattern) {
    $text = [regex]::Replace($text, $pattern, $entry)
} else {
    $idx = $text.LastIndexOf('</Plugins>')
    if ($idx -lt 0) { throw "Ungültige Plugins.config: </Plugins> fehlt." }
    $text = $text.Insert($idx, "  <!-- PDM W+E -->`r`n  $entry`r`n`r`n")
}
[void][xml]$text
[IO.File]::WriteAllText($config, $text, (New-Object System.Text.UTF8Encoding($hasBom)))
Write-Host "Plugins.config: PDM-Plugin aktiviert. Protokoll: $env:LOCALAPPDATA\PdmWE\HiCad\pdm-hicad.log"
