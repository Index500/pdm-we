<#
.SYNOPSIS
  Automatisierter Live-Test des Inventor-Spikes.

  1. Startet Inventor unsichtbar per COM (SilentOperation = keine Dialoge).
  2. Startet den Ereignis-Beobachter (InventorSpikeWatcher.exe), der alle Ereignisse protokolliert.
  3. Oeffnet eine Bestandsbaugruppe NUR LESEND, liest die strukturierte Stueckliste aus Inventor und
     schliesst sie OHNE Speichern.
  4. Oeffnet eine TESTKOPIE, aendert ein iProperty, speichert, speichert unter neuem Namen (im Testordner).
  5. Beendet Inventor. Der Beobachter beendet sich dabei selbst.
  Vorher/nachher werden Pruefsummen des Bestandsordners verglichen.

.PARAMETER ReadOnlyAssembly   Bestandsbaugruppe, die nur geoeffnet wird (keine Speicherung)
.PARAMETER ReadOnlyFolder     Ordner, dessen Dateien vor/nach per Pruefsumme verglichen werden
.PARAMETER TestCopyAssembly   Baugruppe in einem Testordner, die gespeichert werden darf
#>
param(
    [Parameter(Mandatory = $true)][string]$ReadOnlyAssembly,
    [Parameter(Mandatory = $true)][string]$ReadOnlyFolder,
    [Parameter(Mandatory = $true)][string]$TestCopyAssembly,
    [int]$StartTimeoutSeconds = 240
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$watcherExe = Join-Path $here 'bin\InventorSpikeWatcher.exe'
$liveDir = Join-Path $env:LOCALAPPDATA 'PdmWE\InventorSpike\live'
$log = Join-Path $env:LOCALAPPDATA 'PdmWE\InventorSpike\watcher.log'
New-Item -ItemType Directory -Force $liveDir | Out-Null

function Step($msg) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $msg) }
function Items($collection) {
    $list = New-Object System.Collections.ArrayList
    if ($null -eq $collection) { return ,$list }
    $n = 0; try { $n = [int]$collection.Count } catch { return ,$list }
    for ($i = 1; $i -le $n; $i++) { try { [void]$list.Add($collection.Item($i)) } catch { } }
    return ,$list
}
function Hashes($folder) {
    $h = @{}
    Get-ChildItem -LiteralPath $folder -Recurse -File | ForEach-Object { $h[$_.FullName] = (Get-FileHash -LiteralPath $_.FullName).Hash }
    return $h
}

if (Get-Process -Name Inventor -ErrorAction SilentlyContinue) { throw "Inventor laeuft bereits. Bitte schliessen - der Test startet eine eigene Instanz." }
foreach ($p in $ReadOnlyAssembly, $ReadOnlyFolder, $TestCopyAssembly, $watcherExe) { if (-not (Test-Path -LiteralPath $p)) { throw "Nicht gefunden: $p" } }
if ($TestCopyAssembly.StartsWith($ReadOnlyFolder, [StringComparison]::OrdinalIgnoreCase)) { throw "Die Testkopie darf nicht im Bestandsordner liegen." }

Step "Pruefsummen Bestandsordner (vorher) ..."
$before = Hashes $ReadOnlyFolder
Step "  $($before.Count) Dateien"

$inv = $null
$watcher = $null
$results = [ordered]@{ gestartetAm = (Get-Date).ToString('s') }
try {
    # ---- 1. Inventor starten
    Step "Starte Inventor unsichtbar ..."
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $inv = New-Object -ComObject Inventor.Application
    $inv.Visible = $false
    while (-not $inv.Ready) {
        if ($sw.Elapsed.TotalSeconds -gt $StartTimeoutSeconds) { throw "Inventor nicht innerhalb von $StartTimeoutSeconds s bereit." }
        Start-Sleep -Milliseconds 500
    }
    $inv.SilentOperation = $true
    $results['inventorStartSek'] = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
    $results['inventorVersion'] = $inv.SoftwareVersion.DisplayVersion
    Step "  Inventor $($results['inventorVersion']) bereit nach $($results['inventorStartSek']) s"

    # ---- 2. Beobachter starten
    $logLinesBefore = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue).Count
    $watcher = Start-Process -FilePath $watcherExe -PassThru -WindowStyle Minimized
    $ok = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        $new = @(Get-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Skip $logLinesBefore)
        if ($new -match 'Ereignisse angemeldet') { $ok = $true; break }
        if ($new -match 'Inventor laeuft nicht') { break }
    }
    if (-not $ok) { throw "Beobachter hat sich nicht verbunden (siehe watcher.log)." }
    Step "Beobachter verbunden"

    # ---- 3. Bestandsbaugruppe nur lesend oeffnen, Stueckliste aus Inventor lesen
    Step "Oeffne (nur lesend): $ReadOnlyAssembly"
    $sw.Restart()
    $doc = $inv.Documents.Open($ReadOnlyAssembly, $false)
    $results['bestandOeffnenSek'] = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
    Start-Sleep -Seconds 2   # Beobachter Zeit fuer Ereignisse geben
    $bomInfo = [ordered]@{}
    $sw.Restart()
    $bom = $doc.ComponentDefinition.BOM
    $bomInfo['strukturiertWarAktiv'] = [bool]$bom.StructuredViewEnabled
    if (-not $bom.StructuredViewEnabled) { $bom.StructuredViewEnabled = $true }   # nur im Speicher, wird nicht gespeichert
    $structured = $null
    foreach ($v in (Items $bom.BOMViews)) { if ([int]$v.ViewType -eq 62466) { $structured = $v } }
    $rows = New-Object System.Collections.ArrayList
    $empty = 0
    foreach ($r in (Items $structured.BOMRows)) {
        $file = $null; $pn = $null
        try { $cd = $r.ComponentDefinitions.Item(1); $file = $cd.Document.FullFileName; $pn = $cd.Document.PropertySets.Item('Design Tracking Properties').Item('Part Number').Value } catch { }
        if (-not $file) { $empty++ }
        [void]$rows.Add([ordered]@{ pos = "$($r.ItemNumber)"; menge = "$($r.ItemQuantity)"; struktur = "$($r.BOMStructure)"; sachnr = $pn; datei = $file; kinder = $(try { [int]$r.ChildRows.Count } catch { 0 }) })
    }
    $bomInfo['msLesen'] = $sw.ElapsedMilliseconds
    $bomInfo['zeilenObersteEbene'] = $rows.Count
    $bomInfo['zeilenOhneInhalt'] = $empty
    $bomInfo['zeilen'] = $rows
    $results['stuecklisteLive'] = $bomInfo
    $results['bestandDirtyNachBomLesen'] = [bool]$doc.Dirty
    Step "  Stueckliste: $($rows.Count) Zeilen oberste Ebene, $empty ohne Inhalt, $($bomInfo['msLesen']) ms"
    $doc.Close($true)   # SkipSave = true -> NICHT speichern
    Step "  geschlossen ohne Speichern"

    # ---- 4. Testkopie: iProperty aendern, speichern, speichern unter
    Step "Oeffne Testkopie: $TestCopyAssembly"
    $doc = $inv.Documents.Open($TestCopyAssembly, $false)
    Start-Sleep -Seconds 1
    $set = $doc.PropertySets.Item('Inventor User Defined Properties')
    $value = 'Live ' + (Get-Date -Format s)
    try { $set.Item('PDM_LIVE_TEST').Value = $value } catch { [void]$set.Add($value, 'PDM_LIVE_TEST') }
    Step "  iProperty PDM_LIVE_TEST gesetzt, speichere ..."
    $sw.Restart(); $doc.Save(); $results['speichernMs'] = $sw.ElapsedMilliseconds
    Start-Sleep -Seconds 3   # Beobachter exportiert nach dem Speichern
    $saveAs = Join-Path ([IO.Path]::GetDirectoryName($TestCopyAssembly)) ([IO.Path]::GetFileNameWithoutExtension($TestCopyAssembly) + '_SPEICHERNUNTER.iam')
    Step "  Speichern unter: $saveAs"
    $sw.Restart(); $doc.SaveAs($saveAs, $false); $results['speichernUnterMs'] = $sw.ElapsedMilliseconds
    Start-Sleep -Seconds 3
    $results['nachSpeichernUnterDokumentName'] = $doc.FullFileName
    $doc.Close($true)
    Step "  Testkopie geschlossen"
}
catch {
    $results['fehler'] = $_.Exception.Message
    Write-Host "FEHLER: $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    if ($inv) {
        Step "Beende Inventor ..."
        try { $inv.SilentOperation = $false } catch { }
        try { $inv.Quit() } catch { }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($inv)
        $inv = $null
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        for ($i = 0; $i -lt 60 -and (Get-Process -Name Inventor -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
        $left = Get-Process -Name Inventor -ErrorAction SilentlyContinue
        if ($left) { Step "  Inventor reagiert nicht auf Beenden - wird hart beendet"; $left | Stop-Process -Force }
    }
    if ($watcher -and -not $watcher.HasExited) {
        if (-not $watcher.WaitForExit(10000)) { Step "  Beobachter hart beendet"; $watcher.Kill() }
    }
}

Step "Pruefsummen Bestandsordner (nachher) ..."
$after = Hashes $ReadOnlyFolder
$changed = @($before.Keys | Where-Object { -not $after.ContainsKey($_) -or $after[$_] -ne $before[$_] })
$added = @($after.Keys | Where-Object { -not $before.ContainsKey($_) })
$results['bestandUnveraendert'] = ($changed.Count -eq 0 -and $added.Count -eq 0)
$results['bestandGeaendert'] = $changed
$results['bestandNeu'] = $added
Step "  Bestand unveraendert: $($results['bestandUnveraendert']) (geaendert: $($changed.Count), neu: $($added.Count))"

$out = Join-Path $liveDir ("livetest_{0:yyyyMMdd_HHmmss}.json" -f (Get-Date))
[IO.File]::WriteAllText($out, ($results | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding($false)))
Step "Ergebnis: $out"
