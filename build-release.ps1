<#
.SYNOPSIS
  Builds the download packages (self-contained, no .NET/Node/Docker needed to run them).

.DESCRIPTION
  Uses Docker to build, so only Docker is needed on this computer.
  Each package is a folder JobTracker-<platform> with the program, its web pages (wwwroot)
  and appsettings.json, zipped into release/JobTracker-<platform>.zip.

  macOS packages are built by the GitHub workflow (.github/workflows/release.yml) on a Mac,
  because Mac programs must be signed there. Zips made on Windows don't keep the Linux
  "run" permission; after unzipping on Linux run: chmod +x JobTracker

.EXAMPLE
  ./build-release.ps1
  ./build-release.ps1 -Runtimes win-x64
#>
param(
    [string[]] $Runtimes = @('win-x64', 'linux-x64')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'release'
New-Item -ItemType Directory -Force $out | Out-Null

foreach ($rid in $Runtimes) {
    Write-Host "Building $rid ..."
    $stage = Join-Path $out "stage-$rid"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }

    docker build --target release --build-arg "RID=$rid" --output "type=local,dest=$stage" $root
    if ($LASTEXITCODE -ne 0) { throw "docker build failed for $rid" }

    $zip = Join-Path $out "JobTracker-$rid.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Compress-Archive -Path (Join-Path $stage "JobTracker-$rid") -DestinationPath $zip
    Remove-Item -Recurse -Force $stage
    Write-Host "  -> $zip"
}
