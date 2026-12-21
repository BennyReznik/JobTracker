<#
.SYNOPSIS
  Measures how often the chat's AI gets job details right (see "Evaluating the AI" in README.md).

.DESCRIPTION
  Builds Job Tracker and the evaluation with Docker, then sends each made-up posting in
  backend/JobTracker.Evals/Cases through the real chat, on a temporary copy with an empty data folder.
  Your own tracker isn't touched. Results are written to evals-results/.

  It runs your own AI tool (Claude Code or GitHub Copilot), on your plan: one chat message per case and try,
  and each message is several AI calls. Try a few cases first.

.EXAMPLE
  ./run-evals.ps1 -Case all-stated,no-company     # try a few
  ./run-evals.ps1 -Name baseline                  # all the cases
  ./run-evals.ps1 -Name "new prompt" -Tries 3
  ./run-evals.ps1 -Compare evals-results/a.json,evals-results/b.json
#>
param(
    [string[]] $Case,
    [string] $Name,
    [int] $Tries = 1,
    [int] $Parallel = 2,
    [ValidateSet('claude', 'copilot')] [string] $Agent = 'claude',
    [string] $Model,
    [string[]] $Compare
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$results = Join-Path $root 'evals-results'
$bin = Join-Path $results 'bin'
$rid = if ($IsMacOS) { if ((uname -m) -eq 'arm64') { 'osx-arm64' } else { 'osx-x64' } } elseif ($IsLinux) { 'linux-x64' } else { 'win-x64' }
$exe = if ($rid -eq 'win-x64') { '.exe' } else { '' }

docker build -q --target evals --build-arg "RID=$rid" --output "type=local,dest=$bin" $root
if ($LASTEXITCODE -ne 0) { throw 'docker build failed' }
$evals = Join-Path $bin "evals/JobTracker.Evals$exe"

if ($Compare) {
    & $evals compare $Compare[0] $Compare[1]
    exit $LASTEXITCODE
}

$options = @('--app', (Join-Path $bin "JobTracker-$rid/JobTracker$exe"), '--results', $results,
    '--tries', $Tries, '--parallel', $Parallel, '--agent', $Agent)
if ($Case) { $options += '--case', ($Case -join ',') }
if ($Name) { $options += '--name', $Name }
if ($Model) { $options += '--model', $Model }
& $evals run @options
exit $LASTEXITCODE
