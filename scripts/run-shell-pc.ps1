<#
.SYNOPSIS
  Runs Oses.Shell on the PC (window 800x480) against the dev fixture.

.DESCRIPTION
  The fixture src/Oses.Shell/devdata is copied to a working directory (default: %TEMP%\oses-shell-dev) so the
  shell can write to it (launch, last-exit, system.json) without touching the repository. System commands
  (nmcli, timedatectl, amixer, systemctl) are faked on Windows; updates are faked unless -RealUpdates.

  Controls on the PC: arrows, Enter = ✕, Esc = ○, Tab/F1 = Start, F2 = △, Backspace = □, F3 = Select,
  PageUp/PageDown = L1/R1, mouse = touch. Any gamepad works too.

.EXAMPLE
  scripts/run-shell-pc.ps1
.EXAMPLE
  scripts/run-shell-pc.ps1 -Fresh -LastExit '{"id":"demo-runner","version":"1.2.0","code":134,"signal":null,"seconds":42.5}'
.EXAMPLE
  scripts/run-shell-pc.ps1 -Script "menu,wait:300,shot:settings.png" -Screenshot main.png -Frames 2
#>
param(
    [string]$WorkDir = (Join-Path $env:TEMP 'oses-shell-dev'),
    [switch]$Fresh,
    [switch]$RealUpdates,
    [switch]$Release,
    [string]$LastExit,
    [string]$Screenshot,
    [int]$Frames = 0,
    [string]$Script,
    [int]$Battery = -1,
    [switch]$NtpSynced,
    [switch]$NoVolume,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/Oses.Shell/Oses.Shell.csproj'
$fixture = Join-Path $repo 'src/Oses.Shell/devdata'
$config = if ($Release) { 'Release' } else { 'Debug' }

$data = Join-Path $WorkDir 'data'
$run = Join-Path $WorkDir 'run'
if ($Fresh -and (Test-Path $WorkDir)) { Remove-Item -Recurse -Force $WorkDir }
if (-not (Test-Path $data)) {
    New-Item -ItemType Directory -Force $data | Out-Null
    Copy-Item -Recurse -Force (Join-Path $fixture '*') $data
}
New-Item -ItemType Directory -Force $run | Out-Null
if ($LastExit) { [IO.File]::WriteAllText((Join-Path $run 'last-exit'), $LastExit) }

if (-not $NoBuild) {
    dotnet build $project -c $config --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$exe = Join-Path $repo "src/Oses.Shell/bin/$config/net10.0/Oses.Shell.exe"

$env:OSES_SHELL_FAKE_SYSTEM = '1'
$env:OSES_SHELL_FAKE_UPDATES = if ($RealUpdates) { '' } else { '1' }
$env:OSES_SHELL_FAKE_BATTERY = if ($Battery -ge 0) { "$Battery" } else { '' }
$env:OSES_SHELL_FAKE_NTP = if ($NtpSynced) { 'yes' } else { '' }
$env:OSES_SHELL_FAKE_VOLUME = if ($NoVolume) { 'none' } else { '' }

$shellArgs = @('--data', $data, '--run', $run)
if ($Screenshot) { $shellArgs += @('--screenshot', $Screenshot) }
if ($Frames -gt 0) { $shellArgs += @('--frames', "$Frames") }
if ($Script) { $shellArgs += @('--script', $Script) }

& $exe @shellArgs
$code = $LASTEXITCODE
$launch = Join-Path $run 'launch'
if (Test-Path $launch) { Write-Host "launch -> $(Get-Content $launch -Raw)"; Remove-Item $launch }
Write-Host "exit code $code"
exit $code
