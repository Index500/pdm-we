<#
.SYNOPSIS
  Baut den Inventor-Ereignis-Beobachter (InventorSpikeWatcher.exe) mit dem C#-Compiler des .NET Frameworks.
  Kein SDK noetig. Referenziert die Inventor-Interop-Assembly der angegebenen Version und kopiert sie nach bin.
#>
param(
    [string]$InventorDir = 'C:\Program Files\Autodesk\Inventor 2025'
)
$ErrorActionPreference = 'Stop'

$here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw      = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc     = Join-Path $fw 'csc.exe'
$interop = Join-Path $InventorDir 'Bin\Public Assemblies\Autodesk.Inventor.Interop.dll'
$outDir  = Join-Path $here 'bin'
$out     = Join-Path $outDir 'InventorSpikeWatcher.exe'

if (-not (Test-Path $interop)) { throw "Inventor-Interop nicht gefunden: $interop" }
New-Item -ItemType Directory -Force $outDir | Out-Null

# Json.cs wird mit dem HiCAD-Spike geteilt (spaeter: gemeinsame Bibliothek Pdm.Client.Core)
$sources = @(Get-ChildItem (Join-Path $here 'Watcher') -Filter *.cs | ForEach-Object { $_.FullName }) +
           (Join-Path $here '..\HiCad.PdmSpike\Json.cs')

$refs = @('System.dll', 'System.Core.dll', 'System.Windows.Forms.dll') | ForEach-Object { Join-Path $fw $_ }
$refs += $interop

$cscArgs = @('/nologo', '/target:exe', '/optimize+', '/debug:pdbonly', '/platform:x64', '/warn:4', "/out:$out") +
           ($refs | ForEach-Object { "/reference:$_" }) + $sources

Write-Host "Kompiliere Beobachter gegen $interop ..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Kompilierung fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
Copy-Item $interop -Destination $outDir -Force
Write-Host "OK: $out"
