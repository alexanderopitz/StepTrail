# Builds StepTrail as a self-contained application (including the .NET runtime, no separate runtime setup needed)
# and creates the setup from it with Inno Setup 6.
#
# Usage (PowerShell, in the "installer" folder):   .\build-installer.ps1
# Result:                                          installer\output\StepTrail-Setup-<version>.exe
#
# Shipping an update: raise the version in StepTrail.csproj, then
#   .\build-installer.ps1 -Release
# also creates the GitHub release v<version> with the setup (needs the GitHub CLI 'gh' and
# 'gh auth login'). Installed copies of StepTrail find it at their next start.

param(
    [switch]$Release
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'StepTrail\StepTrail.csproj'
$publish = Join-Path $PSScriptRoot 'publish'

# Read the version from the .csproj
[xml]$csproj = Get-Content $project -Encoding UTF8
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '1.0.0' }
Write-Host "Publishing StepTrail $version ..." -ForegroundColor Cyan

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
# Debug symbols (among them ~96 MB libSkiaSharp.pdb from the NuGet package) don't belong in the setup
Get-ChildItem $publish -Filter *.pdb -Recurse | Remove-Item -Force

# Find Inno Setup (default installation or installed per user via winget)
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning "Inno Setup 6 not found. Install it with:  winget install JRSoftware.InnoSetup"
    Write-Host "The published app is ready anyway in: $publish"
    exit 1
}

& $iscc "/DAppVersion=$version" "/DPublishDir=$publish" (Join-Path $PSScriptRoot 'StepTrail.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed." }
$setup = Join-Path $PSScriptRoot "output\StepTrail-Setup-$version.exe"
Write-Host "Done: $setup" -ForegroundColor Green

# ---- GitHub release for the updater ----
$repo = ($csproj.Project.ItemGroup.AssemblyMetadata | Where-Object { $_.Include -eq 'UpdateRepository' } | Select-Object -First 1).Value
$tag  = "v$version"

if (-not $Release) {
    Write-Host ""
    Write-Host "To ship this as an update:" -ForegroundColor Cyan
    if ($repo) { Write-Host "  1. Open https://github.com/$repo/releases/new" }
    else       { Write-Host "  1. In the GitHub repository, open 'Releases' -> 'Draft a new release'" }
    Write-Host "  2. Tag: $tag   (must be higher than the installed version)"
    Write-Host "  3. Attach the file: $setup"
    Write-Host "  4. 'Publish release' - or do all of it automatically with:  .\build-installer.ps1 -Release"
    exit 0
}

if (-not $repo) { throw "No UpdateRepository set in StepTrail.csproj (<AssemblyMetadata Include=""UpdateRepository"" Value=""owner/name"" />)." }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "GitHub CLI not found. Install it with:  winget install GitHub.cli   then:  gh auth login"
}

gh release view $tag --repo $repo *> $null
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists in $repo. Raise the version in StepTrail.csproj." }

Write-Host "Publishing release $tag in $repo ..." -ForegroundColor Cyan
gh release create $tag $setup --repo $repo --title "StepTrail $version" --generate-notes
if ($LASTEXITCODE -ne 0) { throw "gh release create failed." }
Write-Host "Published: https://github.com/$repo/releases/tag/$tag" -ForegroundColor Green
