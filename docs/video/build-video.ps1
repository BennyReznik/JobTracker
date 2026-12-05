# Builds the video guide (out/guide.mp4) from scratch. Needs only Docker.
#  1. Builds the tools image (Node, Playwright, Remotion).
#  2. Builds the Linux download version of Job Tracker from this repo.
#  3. Records the clips against a throwaway copy with made-up jobs (inside Docker, never your real data).
#  4. Renders the video with Remotion.
# Run from anywhere:  pwsh docs/video/build-video.ps1
$ErrorActionPreference = 'Stop'
$video = $PSScriptRoot
$repo = (Resolve-Path "$video/../..").Path

docker build -t jt-video-tools $video
if ($LASTEXITCODE) { throw 'Building the tools image failed.' }

docker build --target release --build-arg RID=linux-x64 --output "type=local,dest=$video/.app" $repo
if ($LASTEXITCODE) { throw 'Building Job Tracker failed.' }

docker run --rm -v "${video}:/video/app" -v "$video/.app/JobTracker-linux-x64:/opt/jobtracker" -e LANG=en_GB.UTF-8 `
  jt-video-tools sh scripts/record.sh
if ($LASTEXITCODE) { throw 'Recording failed.' }

docker run --rm -v "${video}:/video/app" jt-video-tools `
  /video/node_modules/.bin/remotion render src/index.ts Guide out/guide.mp4 --crf=26
if ($LASTEXITCODE) { throw 'Rendering failed.' }

Write-Host "Done: $video\out\guide.mp4"
