<#
.SYNOPSIS
  Baut das HiCAD-Spike-Plugin mit dem C#-Compiler des .NET Frameworks (kein SDK/Visual Studio noetig).

.PARAMETER HiCadDir
  HiCAD-Installationsordner (Standard: C:\HiCAD). Die API-Assemblies werden aus <HiCadDir>\exe\API referenziert.
#>
param(
    [string]$HiCadDir = 'C:\HiCAD'
)
$ErrorActionPreference = 'Stop'

$here   = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc    = Join-Path $fw 'csc.exe'
$api    = Join-Path $HiCadDir 'exe\API'
$outDir = Join-Path $here 'bin'
$out    = Join-Path $outDir 'HiCad.PdmSpike.dll'

if (-not (Test-Path $csc)) { throw "C#-Compiler nicht gefunden: $csc" }
if (-not (Test-Path $api)) { throw "HiCAD-API-Ordner nicht gefunden: $api" }
New-Item -ItemType Directory -Force $outDir | Out-Null

$frameworkRefs = @(
    'System.dll', 'System.Core.dll', 'System.Xaml.dll',
    'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll'
) | ForEach-Object { Join-Path $fw $_ }

# Nur referenzieren, nicht kopieren: HiCAD laedt diese Assemblies selbst.
$hicadRefs = @(
    'ISD.Plugin.dll', 'ISD.Scripting.dll', 'ISD.Utilities.dll',
    'ISD.CAD.Contexts.dll', 'ISD.CAD.Data.dll', 'ISD.CAD.Base.dll',
    'ISD.CAD.IO.dll', 'ISD.CAD.Steel.dll'
) | ForEach-Object { Join-Path $api $_ }

foreach ($r in $hicadRefs) { if (-not (Test-Path $r)) { throw "HiCAD-Assembly fehlt: $r" } }

$sources = Get-ChildItem -Path $here -Filter *.cs | ForEach-Object { $_.FullName }

$cscArgs = @('/nologo', '/target:library', '/optimize+', '/debug:pdbonly', '/platform:x64', '/warn:4',
             "/out:$out", "/lib:$api") +
           ($frameworkRefs + $hicadRefs | ForEach-Object { "/reference:$_" }) +
           $sources

Write-Host "Kompiliere $($sources.Count) Dateien gegen HiCAD-API in $api ..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Kompilierung fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
Write-Host "OK: $out"
