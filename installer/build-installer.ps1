# Baut StepTrail als eigenständige Anwendung (inkl. .NET-Laufzeit, kein separates Runtime-Setup nötig)
# und erzeugt daraus das Setup mit Inno Setup 6.
#
# Aufruf (PowerShell, im Ordner "installer"):   .\build-installer.ps1
# Ergebnis:                                      installer\output\StepTrail-Setup-<Version>.exe
#
# Update ausliefern: Version in StepTrail.csproj erhöhen, dann
#   .\build-installer.ps1 -Release
# erstellt zusätzlich das GitHub-Release v<Version> mit dem Setup (braucht die GitHub-CLI 'gh' und
# 'gh auth login'). Installierte StepTrail-Versionen finden es beim nächsten Start.

param(
    [switch]$Release
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'StepTrail\StepTrail.csproj'
$publish = Join-Path $PSScriptRoot 'publish'

# Version aus der .csproj lesen
[xml]$csproj = Get-Content $project -Encoding UTF8
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '1.0.0' }
Write-Host "StepTrail $version wird veröffentlicht ..." -ForegroundColor Cyan

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish ist fehlgeschlagen." }
# Debug-Symbole (u. a. ~96 MB libSkiaSharp.pdb aus dem NuGet-Paket) gehören nicht ins Setup
Get-ChildItem $publish -Filter *.pdb -Recurse | Remove-Item -Force

# Inno Setup suchen (Standard-Installation oder per winget für den aktuellen Benutzer)
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning "Inno Setup 6 nicht gefunden. Installieren mit:  winget install JRSoftware.InnoSetup"
    Write-Host "Die veröffentlichte App liegt trotzdem fertig in: $publish"
    exit 1
}

& $iscc "/DAppVersion=$version" "/DPublishDir=$publish" (Join-Path $PSScriptRoot 'StepTrail.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC ist fehlgeschlagen." }
$setup = Join-Path $PSScriptRoot "output\StepTrail-Setup-$version.exe"
Write-Host "Fertig: $setup" -ForegroundColor Green

# ---- GitHub-Release für den Updater ----
$repo = ($csproj.Project.ItemGroup.AssemblyMetadata | Where-Object { $_.Include -eq 'UpdateRepository' } | Select-Object -First 1).Value
$tag  = "v$version"

if (-not $Release) {
    Write-Host ""
    Write-Host "Als Update ausliefern:" -ForegroundColor Cyan
    if ($repo) { Write-Host "  1. https://github.com/$repo/releases/new öffnen" }
    else       { Write-Host "  1. Im GitHub-Repository 'Releases' -> 'Draft a new release' öffnen" }
    Write-Host "  2. Tag: $tag   (muss höher sein als die installierte Version)"
    Write-Host "  3. Datei anhängen: $setup"
    Write-Host "  4. 'Publish release' – oder alles automatisch mit:  .\build-installer.ps1 -Release"
    exit 0
}

if (-not $repo) { throw "Kein UpdateRepository in StepTrail.csproj eingetragen (<AssemblyMetadata Include=""UpdateRepository"" Value=""besitzer/name"" />)." }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "GitHub-CLI nicht gefunden. Installieren mit:  winget install GitHub.cli   danach:  gh auth login"
}

gh release view $tag --repo $repo *> $null
if ($LASTEXITCODE -eq 0) { throw "Das Release $tag gibt es in $repo schon. Bitte die Version in StepTrail.csproj erhöhen." }

Write-Host "Release $tag wird in $repo veröffentlicht ..." -ForegroundColor Cyan
gh release create $tag $setup --repo $repo --title "StepTrail $version" --generate-notes
if ($LASTEXITCODE -ne 0) { throw "gh release create ist fehlgeschlagen." }
Write-Host "Veröffentlicht: https://github.com/$repo/releases/tag/$tag" -ForegroundColor Green
