param(
    [string]$GameDir = 'D:\Steam\steamapps\common\Escape from Duckov',
    [string]$CscDll = '',
    [switch]$NoDeploy
)

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$workspaceDir = Split-Path -Parent $projectDir
if ([string]::IsNullOrEmpty($CscDll)) {
    $CscDll = Join-Path $workspaceDir '_tools\roslyn\tasks\netcore\bincore\csc.dll'
}
$managed = Join-Path $GameDir 'Duckov_Data\Managed'
$releaseDir = Join-Path $projectDir 'Release\AutoAim'
$modsDir = Join-Path $GameDir 'Duckov_Data\Mods\AutoAim'
$outDll = Join-Path $releaseDir 'AutoAim.dll'

if (-not (Test-Path $managed)) { throw "Game Managed dir not found: $managed" }
if (-not (Test-Path $CscDll)) { throw "Roslyn csc.dll not found: $CscDll" }
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

$sources = Get-ChildItem -Path $projectDir -Filter '*.cs' -File | ForEach-Object { $_.FullName }
if (-not $sources) { throw "No .cs sources found" }

$names = @(
    'mscorlib.dll',
    'netstandard.dll',
    'TeamSoda.Duckov.Core.dll',
    'TeamSoda.Duckov.Utilities.dll',
    'ItemStatsSystem.dll',
    'UnityEngine.CoreModule.dll',
    'UnityEngine.PhysicsModule.dll',
    'UnityEngine.IMGUIModule.dll',
    'UnityEngine.TextRenderingModule.dll',
    'UnityEngine.JSONSerializeModule.dll',
    'UnityEngine.InputLegacyModule.dll'
)
$refs = @()
foreach ($n in $names) {
    $refs += ('-r:' + $managed + '\' + $n)
}

$argsList = @($CscDll, '-nologo', '-target:library', '-nostdlib+', '-optimize+') + $refs + @(('-out:' + $outDll)) + $sources
$output = & dotnet @argsList 2>&1
$output | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw "Compile failed (exit $LASTEXITCODE)" }

Copy-Item -Path (Join-Path $projectDir 'info.ini') -Destination (Join-Path $releaseDir 'info.ini') -Force
$preview = Join-Path $projectDir 'preview.png'
if (Test-Path $preview) { Copy-Item -Path $preview -Destination (Join-Path $releaseDir 'preview.png') -Force }
$readme = Join-Path $workspaceDir 'README.md'
if (Test-Path $readme) { Copy-Item -Path $readme -Destination (Join-Path $releaseDir 'README.md') -Force }
Write-Host "Built: $outDll"

if (-not $NoDeploy) {
    New-Item -ItemType Directory -Force -Path $modsDir | Out-Null
    Copy-Item -Path (Join-Path $releaseDir 'AutoAim.dll') -Destination $modsDir -Force
    Copy-Item -Path (Join-Path $releaseDir 'info.ini') -Destination $modsDir -Force
    if (Test-Path $preview) { Copy-Item -Path $preview -Destination $modsDir -Force }
    if (Test-Path $readme) { Copy-Item -Path $readme -Destination $modsDir -Force }
    Write-Host "Deployed: $modsDir"
}
