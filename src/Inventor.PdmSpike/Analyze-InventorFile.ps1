<#
.SYNOPSIS
  PDM-Spike Inventor: liest eine Inventor-Datei (.iam/.ipt/.idw/.dwg) OHNE laufendes Inventor ueber den
  Apprentice Server und exportiert alles, was ein PDM beim Einchecken braeuchte, als JSON:
  Referenzgraph (Datei -> Datei), iProperties je Dokument, BOM-Struktur, Datei-Hashes, Laufzeiten.

  Rein lesend: Es wird nichts gespeichert und kein Inventor-Projekt aktiviert.

.EXAMPLE
  .\Analyze-InventorFile.ps1 -File "C:\...\Uebersicht.iam"
#>
param(
    [Parameter(Mandatory = $true)][string]$File,
    [string]$OutDir = (Join-Path $env:LOCALAPPDATA 'PdmWE\InventorSpike\exports'),
    [switch]$NoHash
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $File)) { throw "Datei nicht gefunden: $File" }
$File = (Resolve-Path $File).Path

# Dokumenttypen (Inventor DocumentTypeEnum)
$docTypes = @{ 12290 = 'Part'; 12291 = 'Assembly'; 12292 = 'Drawing'; 12293 = 'Presentation'; 12289 = 'Unknown'; 12294 = 'DesignElement'; 12295 = 'ForeignModel'; 12297 = 'SAT'; 12296 = 'NoDocument' }
# BOMStructureEnum
$bomStructs = @{ 51969 = 'Default'; 51970 = 'Normal'; 51971 = 'Phantom'; 51972 = 'Reference'; 51973 = 'Purchased'; 51974 = 'Inseparable'; 51975 = 'Varies' }
# PDM-relevante Standard-iProperties
$wantedProps = @{
    'Design Tracking Properties'   = @('Part Number', 'Description', 'Revision Number', 'Stock Number', 'Material', 'Mass', 'Designer', 'Project', 'Vendor', 'Cost Center', 'Engineer', 'Design Status', 'Creation Time', 'Last Updated With')
    'Inventor Summary Information' = @('Title', 'Subject', 'Author', 'Keywords', 'Comments', 'Revision Number')
    'Inventor Document Summary Information' = @('Company', 'Category', 'Manager')
}

function Safe([scriptblock]$sb) { try { & $sb } catch { "FEHLER: $($_.Exception.Message)" } }

# Inventor-COM-Auflistungen sind 1-basiert und nicht alle per foreach durchlaufbar -> ueber Index lesen
function Items($collection) {
    $list = New-Object System.Collections.ArrayList
    if ($null -eq $collection) { return ,$list }
    $n = 0; try { $n = [int]$collection.Count } catch { return ,$list }
    for ($i = 1; $i -le $n; $i++) { try { [void]$list.Add($collection.Item($i)) } catch { } }
    return ,$list
}

function Get-Sha256([string]$path) {
    if ($NoHash) { return $null }
    try { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant() } catch { "FEHLER: $($_.Exception.Message)" }
}

function Read-Props($doc) {
    $result = [ordered]@{}
    foreach ($setName in $wantedProps.Keys) {
        $set = $null; try { $set = $doc.PropertySets.Item($setName) } catch { continue }
        foreach ($name in $wantedProps[$setName]) {
            try { $v = $set.Item($name).Value; if ($null -ne $v -and "$v".Trim() -ne '') { $result[$name] = "$v" } } catch { }
        }
    }
    $custom = [ordered]@{}
    try {
        foreach ($p in (Items $doc.PropertySets.Item('Inventor User Defined Properties'))) {
            try { $v = $p.Value; if ($null -ne $v -and "$v".Trim() -ne '') { $custom[$p.Name] = "$v" } } catch { }
        }
    } catch { }
    if ($custom.Count -gt 0) { $result['_benutzerdefiniert'] = $custom }
    return $result
}

$sw = [Diagnostics.Stopwatch]::StartNew()
$app = New-Object -ComObject Inventor.ApprenticeServer
$tStart = $sw.ElapsedMilliseconds
$doc = $app.Open($File)
$tOpen = $sw.ElapsedMilliseconds - $tStart

# ---- Referenzgraph ueber File-Objekte (das, was ein PDM als Beziehungen speichert)
$files = [ordered]@{}
$edges = New-Object System.Collections.ArrayList
$missing = 0
$queue = New-Object System.Collections.Queue
$queue.Enqueue($doc.File)
$seen = @{}
while ($queue.Count -gt 0) {
    $f = $queue.Dequeue()
    $key = $f.FullFileName
    if ($seen.ContainsKey($key)) { continue }
    $seen[$key] = $true
    foreach ($fd in (Items $f.ReferencedFileDescriptors)) {
        $isMissing = $false; try { $isMissing = [bool]$fd.ReferenceMissing } catch { }
        if ($isMissing) { $missing++ }
        [void]$edges.Add([ordered]@{
            von     = $key
            nach    = (Safe { $fd.FullFileName })
            relativ = (Safe { $fd.RelativeFileName })
            fehlt   = $isMissing
        })
        if (-not $isMissing) { try { $queue.Enqueue($fd.ReferencedFile) } catch { } }
    }
}
$tGraph = $sw.ElapsedMilliseconds - $tStart - $tOpen

# ---- Dokumente: iProperties, Typ, BOM-Struktur, Version, Hash
$allDocs = New-Object System.Collections.ArrayList
[void]$allDocs.Add($doc)
foreach ($d in (Items $doc.AllReferencedDocuments)) { [void]$allDocs.Add($d) }
$contentCenter = 0
foreach ($d in $allDocs) {
    $path = $d.FullFileName
    $isCC = $path -match '\\Content Center Files\\'
    if ($isCC) { $contentCenter++ }
    $info = [ordered]@{
        typ               = $docTypes[[int]$d.DocumentType]
        gespeichertMit    = (Safe { $d.SoftwareVersionSaved.DisplayVersion })
        contentCenter     = $isCC
        bomStruktur       = (Safe { $bs = [int]$d.ComponentDefinition.BOMStructure; if ($bomStructs.ContainsKey($bs)) { $bomStructs[$bs] } else { "$bs" } })
        iProperties       = (Read-Props $d)
    }
    # Mengen je Baugruppe aus den eingebauten Komponenten (robuster als die BOM-Ansicht,
    # die Apprentice bei fehlenden Referenzen leer liefert)
    if ([int]$d.DocumentType -eq 12291) {
        $counts = [ordered]@{}
        $suppressed = 0
        foreach ($o in (Items $d.ComponentDefinition.Occurrences)) {
            $isSup = $false; try { $isSup = [bool]$o.Suppressed } catch { }
            if ($isSup) { $suppressed++; continue }
            $target = $null; try { $target = $o.Definition.Document.FullFileName } catch { }
            if (-not $target) { try { $target = 'NICHT AUFGELOEST: ' + $o.Name } catch { $target = 'NICHT AUFGELOEST' } }
            if (-not $counts.Contains($target)) { $counts[$target] = 0 }
            $counts[$target]++
        }
        $info['komponenten'] = @($counts.Keys | ForEach-Object { [ordered]@{ datei = $_; menge = $counts[$_] } })
        $info['unterdrueckt'] = $suppressed
    }
    if (Test-Path -LiteralPath $path) {
        $fi = Get-Item -LiteralPath $path
        $info['groesseBytes'] = $fi.Length
        $info['geaendertAm'] = $fi.LastWriteTime.ToString('s')
        $info['nurInCloud'] = [bool]($fi.Attributes -band 0x400000)
        $info['sha256'] = if ($info['nurInCloud']) { 'uebersprungen (nur in Cloud)' } else { Get-Sha256 $path }
    }
    $files[$path] = $info
}
$tDocs = $sw.ElapsedMilliseconds - $tStart - $tOpen - $tGraph

# ---- Strukturierte Stueckliste (nur lesbar, wenn in der Datei aktiviert - Apprentice kann nichts aktivieren)
$bom = $null
if ([int]$doc.DocumentType -eq 12291) {
    $bom = [ordered]@{}
    try {
        $views = Items $doc.ComponentDefinition.BOM.BOMViews
        $bom['ansichten'] = @($views | ForEach-Object { "$($_.Name) (Typ $($_.ViewType))" })
        function Read-Rows($rows, $depth) {
            $list = New-Object System.Collections.ArrayList
            foreach ($r in (Items $rows)) {
                $cd = $null; try { $cd = $r.ComponentDefinitions.Item(1) } catch { }
                $row = [ordered]@{
                    pos     = (Safe { $r.ItemNumber })
                    menge   = (Safe { "$($r.ItemQuantity)" })
                    datei   = (Safe { $cd.Document.FullFileName })
                    sachnr  = (Safe { $cd.Document.PropertySets.Item('Design Tracking Properties').Item('Part Number').Value })
                    struktur = (Safe { $bs = [int]$r.BOMStructure; if ($bomStructs.ContainsKey($bs)) { $bomStructs[$bs] } else { "$bs" } })
                }
                if ($depth -lt 20) { try { if ($r.ChildRows -and $r.ChildRows.Count -gt 0) { $row['kinder'] = Read-Rows $r.ChildRows ($depth + 1) } } catch { } }
                [void]$list.Add($row)
            }
            return ,$list
        }
        # BOMViewTypeEnum: 62465 = Modelldaten, 62466 = Strukturiert, 62467 = Nur Bauteile
        $structured = $null; $partsOnly = $null
        foreach ($v in $views) {
            if ([int]$v.ViewType -eq 62466) { $structured = $v }
            if ([int]$v.ViewType -eq 62467) { $partsOnly = $v }
        }
        if ($structured) {
            $bom['strukturiert'] = Read-Rows $structured.BOMRows 0
            $empty = @($bom['strukturiert'] | Where-Object { -not $_.datei -or "$($_.datei)" -like 'FEHLER*' }).Count
            if ($empty -gt 0) { $bom['hinweis'] = "$empty Zeilen ohne Inhalt: Apprentice konnte die Stueckliste nicht berechnen (oft bei fehlenden Referenzen). Mengen siehe 'komponenten' je Baugruppe." }
        }
        else { $bom['hinweis'] = 'Strukturansicht in der Datei nicht aktiviert - nur mit Inventor/Add-in auslesbar' }
        if ($partsOnly) { $bom['nurBauteile'] = Read-Rows $partsOnly.BOMRows 19 }
    } catch {
        $bom['fehler'] = $_.Exception.Message
    }
}
$tBom = $sw.ElapsedMilliseconds - $tStart - $tOpen - $tGraph - $tDocs

$result = [ordered]@{
    exportiertAm       = (Get-Date).ToString('s')
    rechner            = $env:COMPUTERNAME
    apprenticeVersion  = (Safe { $app.SoftwareVersion.DisplayVersion })
    aktivesProjekt     = (Safe { $app.DesignProjectManager.ActiveDesignProject.FullFileName })
    datei              = $File
    typ                = $docTypes[[int]$doc.DocumentType]
    statistik          = [ordered]@{
        dokumente          = $files.Count
        referenzen         = $edges.Count
        fehlendeReferenzen = $missing
        contentCenterTeile = $contentCenter
        msApprenticeStart  = $tStart
        msOeffnen          = $tOpen
        msReferenzgraph    = $tGraph
        msDokumenteUndHash = $tDocs
        msStueckliste      = $tBom
    }
    dokumente          = $files
    referenzen         = $edges
    stueckliste        = $bom
}

try { $doc.Close() } catch { }
try { $app.Close() } catch { }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$name = [IO.Path]::GetFileNameWithoutExtension($File) -replace '[^\w\-\. ]', '_'
$out = Join-Path $OutDir ("{0}_{1:yyyyMMdd_HHmmss}.json" -f $name, (Get-Date))
[IO.File]::WriteAllText($out, ($result | ConvertTo-Json -Depth 30), (New-Object Text.UTF8Encoding($false)))

"{0}: {1} Dokumente, {2} Referenzen ({3} fehlend), {4} Content-Center-Teile" -f $name, $files.Count, $edges.Count, $missing, $contentCenter
"Zeiten [ms]: Start {0}, Oeffnen {1}, Referenzgraph {2}, Dokumente+Hash {3}, Stueckliste {4}" -f $tStart, $tOpen, $tGraph, $tDocs, $tBom
"Export: $out"
