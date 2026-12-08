<#
.SYNOPSIS
  Publishes the unpackaged Automation Portal build: builds\AutomationPortal\ (AutomationPortal.exe + ap.exe + gallery, self-contained win-x64)
  and builds\AutomationPortal-<version>-win-x64.zip. With -Arch arm64 the output goes to builds\AutomationPortal-arm64\.
.PARAMETER Arch        x64 (default) or arm64.
.PARAMETER NoZip       Skip the zip.
.PARAMETER NoReadyToRun  Skip ReadyToRun precompilation (smaller, but slower to start).
.PARAMETER DryRun      Validate configuration and print planned actions without publishing or writing files.
#>
param(
    [ValidateSet('x64', 'arm64')][string]$Arch = 'x64',
    [switch]$NoZip,
    [switch]$NoReadyToRun,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$builds = Join-Path $root 'builds'
$out = Join-Path $builds $(if ($Arch -eq 'x64') { 'AutomationPortal' } else { "AutomationPortal-$Arch" })
$rid = "win-$Arch"

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '1.0.0' }

$projects = 'src\AutomationPortal.App\AutomationPortal.App.csproj', 'src\AutomationPortal.Cli\AutomationPortal.Cli.csproj'
if ($DryRun) {
    foreach ($project in $projects) {
        $projPath = Join-Path $root $project
        if (-not (Test-Path $projPath)) { throw "Project not found: $projPath" }
        Write-Host "[DryRun] Would publish $project -> $out ($rid)"
    }
    if (-not (Test-Path (Join-Path $root 'gallery'))) { throw 'The gallery folder is missing from repository root.' }
    Write-Host "[DryRun] Would strip *.pdb from $out and run check-leaks.ps1"
    if (-not $NoZip) {
        $zip = Join-Path $builds "AutomationPortal-$version-$rid.zip"
        Write-Host "[DryRun] Would compress $out -> $zip"
    }
    return
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$common = @('-c', 'Release', '-r', $rid, '--self-contained', 'true', '-o', $out,
            '-p:NoPdb=true', '-p:DebugType=none', '-p:DebugSymbols=false', '-p:CopyOutputSymbolsToPublishDirectory=false',
            '-p:PublishSingleFile=false', '-p:SatelliteResourceLanguages=en')
if (-not $NoReadyToRun) { $common += '-p:PublishReadyToRun=true' }

foreach ($project in $projects) {
    Write-Host "Publishing $project ..."
    & dotnet publish (Join-Path $root $project) @common
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project (exit $LASTEXITCODE)" }
}

foreach ($exe in 'AutomationPortal.exe', 'ap.exe') {
    if (-not (Test-Path (Join-Path $out $exe))) { throw "$exe is missing from $out" }
}
if (-not (Test-Path (Join-Path $out 'gallery'))) { throw "The gallery folder is missing from $out" }

Get-ChildItem $out -Filter '*.pdb' -Recurse -File -ErrorAction SilentlyContinue | Remove-Item -Force
& (Join-Path $PSScriptRoot 'check-leaks.ps1') -Path $out

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Published to {0} ({1:N0} MB)" -f $out, $size)

if (-not $NoZip) {
    $zip = Join-Path $builds "AutomationPortal-$version-$rid.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host ("Zip: {0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}
