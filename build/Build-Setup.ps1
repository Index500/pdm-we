<#
.SYNOPSIS
  Baut das Setup von PDM W+E: eine einzige exe mit Server und Explorer (Erweiterungsplan 9.4).

.DESCRIPTION
  Tests -> Server und Explorer self-contained veroeffentlichen -> payload.zip -> Setup als eine exe mit
  eingebetteter payload.zip -> SHA-256-Pruefsummen. Ergebnis in artifacts\:
    PDM-WE-Setup-<Version>.exe
    PDM-WE-Setup-<Version>.exe.sha256

  Code-Signatur ist vorerst nicht eingerichtet (Entscheidung 12). Der Schalter -Sign ist vorbereitet und bricht
  mit einem Hinweis ab, solange keine Signatur konfiguriert ist.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\Build-Setup.ps1
  powershell -ExecutionPolicy Bypass -File build\Build-Setup.ps1 -Version 0.5.1 -SkipTests
#>
param(
    [string]$Version,
    [switch]$SkipTests,
    [switch]$Sign
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$staging = Join-Path $artifacts 'staging'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') ist fehlgeschlagen (Code $LASTEXITCODE)." }
}

if ($Sign) {
    throw 'Code-Signatur ist noch nicht eingerichtet (Entscheidung 12: vorerst ohne Signatur). Siehe docs\Plan-Erweiterung-Zeichnungen-Ableitungen-Attribute.md, Abschnitt 9.4.'
}

if (-not $Version) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props')
    $Version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version '$Version' ist ungueltig (erwartet z. B. 0.5.0)." }
Write-Host "PDM W+E Setup $Version" -ForegroundColor Green

if (-not $SkipTests) {
    Step 'Tests'
    Invoke-Dotnet test (Join-Path $root 'PdmWE.slnx') -c Release --nologo
}

Step 'Aufraeumen'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $staging 'payload') | Out-Null

$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', "-p:Version=$Version", '--nologo')

Step 'Server veroeffentlichen'
$serverOut = Join-Path $staging 'payload\server'
Invoke-Dotnet publish (Join-Path $root 'src\Pdm.Server\Pdm.Server.csproj') @common -o $serverOut
# Entwicklungs-Einstellungen gehoeren nicht in die Installation
Remove-Item -LiteralPath (Join-Path $serverOut 'appsettings.Development.json') -ErrorAction SilentlyContinue
Get-ChildItem -LiteralPath $serverOut -Filter *.pdb | Remove-Item -Force

Step 'Explorer veroeffentlichen'
$explorerOut = Join-Path $staging 'payload\explorer'
Invoke-Dotnet publish (Join-Path $root 'src\Pdm.Explorer\Pdm.Explorer.csproj') @common -o $explorerOut
Get-ChildItem -LiteralPath $explorerOut -Filter *.pdb | Remove-Item -Force

Step 'Worker veroeffentlichen'
$workerOut = Join-Path $staging 'payload\worker'
Invoke-Dotnet publish (Join-Path $root 'src\Pdm.Worker\Pdm.Worker.csproj') @common -o $workerOut
Get-ChildItem -LiteralPath $workerOut -Filter *.pdb | Remove-Item -Force

foreach ($exe in @((Join-Path $serverOut 'PdmServer.exe'), (Join-Path $explorerOut 'PdmExplorer.exe'), (Join-Path $workerOut 'PdmWorker.exe'))) {
    if (-not (Test-Path -LiteralPath $exe)) { throw "Fehlt nach dem Veroeffentlichen: $exe" }
}

Step 'HiCAD-Plugin bauen'
# Nur mit installiertem HiCAD (API-Assemblies); sonst enthaelt das Setup kein HiCAD-Plugin.
$hiCadApi = if ($env:PDM_HICAD_API) { $env:PDM_HICAD_API } else { 'C:\HiCAD\exe\API' }
if (Test-Path (Join-Path $hiCadApi 'ISD.Plugin.dll')) {
    $hiCadOut = Join-Path $staging 'payload\hicad'
    Invoke-Dotnet build (Join-Path $root 'src\Pdm.HiCad\Pdm.HiCad.csproj') -c Release "-p:Version=$Version" "-p:HiCadApi=$hiCadApi" -o $hiCadOut
    Get-ChildItem $hiCadOut -File | Where-Object { $_.Extension -notin '.dll', '.pdb', '.config' } | Remove-Item -Force
} else {
    Write-Warning "HiCAD-API nicht gefunden ($hiCadApi): Setup ohne HiCAD-Plugin."
}

Step 'Inventor-Add-in bauen'
# Nur mit installiertem Inventor 2025 (Autodesk.Inventor.Interop); Inventor bringt die .NET-8-Laufzeit mit.
$inventorApi = if ($env:PDM_INVENTOR_API) { $env:PDM_INVENTOR_API } else { 'C:\Program Files\Autodesk\Inventor 2025\Bin\Public Assemblies' }
if (Test-Path (Join-Path $inventorApi 'Autodesk.Inventor.Interop.dll')) {
    $inventorOut = Join-Path $staging 'payload\inventor'
    Invoke-Dotnet build (Join-Path $root 'src\Pdm.Inventor\Pdm.Inventor.csproj') -c Release "-p:Version=$Version" "-p:InventorApi=$inventorApi" -o $inventorOut
    Get-ChildItem -LiteralPath $inventorOut -Filter *.pdb -Recurse | Remove-Item -Force
} else {
    Write-Warning "Inventor-API nicht gefunden ($inventorApi): Setup ohne Inventor-Add-in."
}

Step 'payload.zip'
$payloadZip = Join-Path $staging 'payload.zip'
# Eintraege selbst schreiben: ZipFile.CreateFromDirectory unter Windows PowerShell 5.1 benutzt '\' als Trenner
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$payloadDir = (Resolve-Path -LiteralPath (Join-Path $staging 'payload')).Path.TrimEnd('\') + '\'
$zip = [System.IO.Compression.ZipFile]::Open($payloadZip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem -LiteralPath $payloadDir -Recurse -File) {
        $name = $file.FullName.Substring($payloadDir.Length).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $zip.Dispose() }
'{0:N1} MB' -f ((Get-Item -LiteralPath $payloadZip).Length / 1MB) | Write-Host

Step 'Setup bauen'
$setupOut = Join-Path $staging 'setup'
Invoke-Dotnet publish (Join-Path $root 'src\Pdm.Setup\Pdm.Setup.csproj') @common -o $setupOut `
    '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' `
    "-p:SetupPayload=$payloadZip"

$target = Join-Path $artifacts "PDM-WE-Setup-$Version.exe"
Copy-Item -LiteralPath (Join-Path $setupOut 'PDM-WE-Setup.exe') -Destination $target -Force

Step 'Pruefsummen'
$hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  PDM-WE-Setup-$Version.exe" | Set-Content -LiteralPath "$target.sha256" -Encoding ASCII
$size = (Get-Item -LiteralPath $target).Length / 1MB

Write-Host ''
Write-Host ('Fertig: {0} ({1:N1} MB)' -f $target, $size) -ForegroundColor Green
Write-Host "SHA-256: $hash"
Write-Host 'Hinweis: unsigniert (Entscheidung 12). Windows zeigt beim Start "Unbekannter Herausgeber".'
