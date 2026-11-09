<#
.SYNOPSIS
  Entfernt das Spike-Plugin wieder aus HiCAD (Eintrag in Plugins.config + DLL).
  Die Sicherung Plugins.config.vor-pdm-spike.bak bleibt erhalten.
#>
param(
    [string]$HiCadDir = 'C:\HiCAD'
)
$ErrorActionPreference = 'Stop'

$pluginsDir = Join-Path $HiCadDir 'exe\Plugins'
$config     = Join-Path $pluginsDir 'Plugins.config'
$assembly   = 'HiCad.PdmSpike.dll'

$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^HiCAD(\d{4})?$' }
if ($running) { throw "HiCAD laeuft noch. Bitte HiCAD beenden und erneut ausfuehren." }

# Zeilengenau entfernen, damit der Rest der ISD-Datei unveraendert bleibt.
$bytes  = [IO.File]::ReadAllBytes($config)
$hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
$text   = [IO.File]::ReadAllText($config)
$before = $text
$text = [regex]::Replace($text, '(?m)^[ \t]*<!-- PDM W\+E: technischer Spike[^\r\n]*-->\r?\n', '')
$text = [regex]::Replace($text, '(?m)^[ \t]*<Plugin\s+Assembly="' + [regex]::Escape($assembly) + '"[^>]*/>\r?\n(\r?\n)?', '')
if ($text -ne $before) {
    [void][xml]$text
    [IO.File]::WriteAllText($config, $text, (New-Object System.Text.UTF8Encoding($hasBom)))
    Write-Host "Eintrag aus Plugins.config entfernt."
}

foreach ($f in 'HiCad.PdmSpike.dll', 'HiCad.PdmSpike.pdb') {
    $p = Join-Path $pluginsDir $f
    if (Test-Path $p) { Remove-Item $p -Force; Write-Host "Geloescht: $p" }
}
Write-Host "Deinstalliert. Protokolle/Exporte bleiben unter $env:LOCALAPPDATA\PdmWE\HiCadSpike erhalten."
