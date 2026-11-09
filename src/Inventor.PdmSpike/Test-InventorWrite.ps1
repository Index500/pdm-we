<#
.SYNOPSIS
  PDM-Spike Inventor: Schreibtest OHNE laufendes Inventor (Apprentice Server), ausschliesslich an einer KOPIE.

  1. Kopiert den Quellordner in einen Testordner.
  2. Prueft, dass alle Referenzen der kopierten Baugruppe in die Kopie zeigen (sonst Abbruch, nichts wird geschrieben).
  3. Schreibt ein benutzerdefiniertes iProperty (PDM_SPIKE_TEST) in alle Dokumente (PropertySets.FlushToFile).
  4. Kopiert ein Bauteil unter neuem Namen und biegt die Referenz der Baugruppe darauf um (ReplaceReference + FileSaveAs).
  5. Oeffnet alles neu und prueft: Werte vorhanden? Referenz umgebogen? Mit welcher Inventor-Version gespeichert?

.EXAMPLE
  .\Test-InventorWrite.ps1 -SourceFolder "C:\...\25031 ...\06_Zeichnungen" -Assembly "01_Baugruppe\25031.iam"
#>
param(
    [Parameter(Mandatory = $true)][string]$SourceFolder,
    [Parameter(Mandatory = $true)][string]$Assembly,
    [string]$TestRoot = (Join-Path $env:LOCALAPPDATA 'PdmWE\InventorSpike\schreibtest')
)
$ErrorActionPreference = 'Stop'

function Items($collection) {
    $list = New-Object System.Collections.ArrayList
    if ($null -eq $collection) { return ,$list }
    $n = 0; try { $n = [int]$collection.Count } catch { return ,$list }
    for ($i = 1; $i -le $n; $i++) { try { [void]$list.Add($collection.Item($i)) } catch { } }
    return ,$list
}
function AllDocs($root) {
    $list = New-Object System.Collections.ArrayList
    [void]$list.Add($root)
    foreach ($d in (Items $root.AllReferencedDocuments)) { [void]$list.Add($d) }
    return ,$list
}
function Ver($d) { try { $d.SoftwareVersionSaved.DisplayVersion } catch { '?' } }
function Custom($d, $name) {
    try { $d.PropertySets.Item('Inventor User Defined Properties').Item($name).Value } catch { $null }
}

# ---- 1. Kopie anlegen
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$copy = Join-Path $TestRoot $stamp
New-Item -ItemType Directory -Force $copy | Out-Null
Copy-Item -Path (Join-Path $SourceFolder '*') -Destination $copy -Recurse -Force
$asmPath = Join-Path $copy $Assembly
"Kopie angelegt: $copy"

$app = New-Object -ComObject Inventor.ApprenticeServer
$value = "Spike $stamp"

# ---- 2. Sicherheitspruefung: alle Referenzen muessen in der Kopie liegen
$doc = $app.Open($asmPath)
$docs = AllDocs $doc
$outside = @($docs | Where-Object { -not $_.FullFileName.StartsWith($copy, [StringComparison]::OrdinalIgnoreCase) })
"Dokumente: $($docs.Count), davon ausserhalb der Kopie: $($outside.Count)"
if ($outside.Count -gt 0) {
    $outside | ForEach-Object { "  AUSSERHALB: $($_.FullFileName)" }
    $doc.Close(); $app.Close()
    throw "Abbruch: Referenzen zeigen nicht (nur) in die Kopie. Es wurde nichts geschrieben."
}
$before = @{}
foreach ($d in $docs) { $before[$d.FullFileName] = Ver $d }

# ---- 3. iProperty schreiben
$sw = [Diagnostics.Stopwatch]::StartNew()
foreach ($d in $docs) {
    $set = $d.PropertySets.Item('Inventor User Defined Properties')
    try { $set.Item('PDM_SPIKE_TEST').Value = $value } catch { [void]$set.Add($value, 'PDM_SPIKE_TEST') }
    $d.PropertySets.FlushToFile()
}
"iProperty PDM_SPIKE_TEST in $($docs.Count) Dokumente geschrieben ($($sw.ElapsedMilliseconds) ms)"

# ---- 4. Referenz umbiegen (Copy-Design-Fall)
$part = $null
foreach ($fd in (Items $doc.File.ReferencedFileDescriptors)) { if ($fd.FullFileName -like '*.ipt') { $part = $fd; break } }
$newPart = $null
if ($part) {
    $oldPart = $part.FullFileName
    $newPart = Join-Path ([IO.Path]::GetDirectoryName($oldPart)) ([IO.Path]::GetFileNameWithoutExtension($oldPart) + '_PDMKOPIE.ipt')
    Copy-Item $oldPart $newPart
    $part.ReplaceReference($newPart)
    $fsa = $app.FileSaveAs
    $fsa.AddFileToSave($doc, $doc.FullFileName)
    $fsa.ExecuteSave()
    "Referenz umgebogen: $([IO.Path]::GetFileName($oldPart)) -> $([IO.Path]::GetFileName($newPart)), Baugruppe gespeichert"
}
$doc.Close()

# ---- 5. Neu oeffnen und pruefen
$doc = $app.Open($asmPath)
$docs = AllDocs $doc
$ok = $true
"--- Pruefung nach dem Neuoeffnen ---"
foreach ($d in $docs) {
    $v = Custom $d 'PDM_SPIKE_TEST'
    $vb = $before[$d.FullFileName]; if (-not $vb) { $vb = '(neu)' }
    $hit = ($v -eq $value)
    if (-not $hit) { $ok = $false }
    "  {0,-28} PDM_SPIKE_TEST={1,-5} Version vorher={2,-6} nachher={3}" -f [IO.Path]::GetFileName($d.FullFileName), $hit, $vb, (Ver $d)
}
if ($newPart) {
    $refs = @((Items $doc.File.ReferencedFileDescriptors) | ForEach-Object { $_.FullFileName })
    $redirected = $refs -contains $newPart
    if (-not $redirected) { $ok = $false }
    "  Referenz zeigt auf neue Datei: $redirected"
    $refs | ForEach-Object { "    -> $([IO.Path]::GetFileName($_))" }
}
$doc.Close(); $app.Close()
""
if ($ok) { "ERGEBNIS: OK - Schreiben und Umbiegen funktionieren offline." } else { "ERGEBNIS: FEHLGESCHLAGEN - Details oben." }
"Testordner (kann geloescht werden): $copy"
