<#
.SYNOPSIS
  Drives Oses.Shell on the PC through every screen with --script and saves screenshots to docs/shell-screens/.
  Uses the dev fixture, fake system commands and fake updates (see run-shell-pc.ps1).
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$run = Join-Path $PSScriptRoot 'run-shell-pc.ps1'
$shots = Join-Path $repo 'docs/shell-screens'
New-Item -ItemType Directory -Force $shots | Out-Null
Push-Location $shots
try {
    # Main → settings → Wi-Fi → keyboard → time zone → date/time → volume → palette → screensaver → gamepad → updates → about → power off.
    & $run -Fresh -Script ("wait:300,shot:01-main.png,menu,wait:500,shot:02-settings.png," +
        "confirm,wait:200,shot:03-wifi-scan.png,idle,wait:100,shot:04-wifi.png," +
        "down,confirm,wait:200,text:MyPass,right,right,shot:05-osk-en.png,select,wait:100,shot:06-osk-ru.png,back,wait:100,back,wait:200," +
        "down,confirm,wait:200,shot:38-bluetooth-off.png,confirm,wait:2200,shot:39-bluetooth-search.png,wait:2500,down,confirm,wait:2200,shot:40-bluetooth-connected.png,back,wait:200," +
        "down,confirm,idle,wait:100,shot:07-tz.png,confirm,wait:200,shot:08-tz-russia.png,back,back,wait:200," +
        "down,confirm,wait:200,shot:09-datetime.png,back,wait:100,down,right,right,wait:100,shot:10-volume.png," +
        "down,confirm,wait:200,shot:32-palette.png,down,right,wait:100,shot:33-palette-grape.png,back,wait:100," +
        "down,confirm,wait:200,shot:34-screensaver.png,back,wait:100,down,confirm,wait:200,shot:35-gamepad.png,back,wait:100," +
        "down,confirm,wait:200,shot:36-saves-games.png,confirm,wait:300,shot:37-saves.png,back,back,wait:100," +
        "down,confirm,wait:300,shot:11-updates-checking.png,idle,wait:100,shot:12-updates.png," +
        "confirm,wait:200,shot:13-update-confirm.png,confirm,wait:1600,shot:14-update-progress.png,back,wait:300,shot:15-update-cancelled.png," +
        "back,wait:3000,down,confirm,wait:200,shot:16-about.png,back,down,confirm,wait:200,shot:17-poweroff.png,back,back,wait:300,shot:18-main-badges.png")

    # Failed game, battery, Wi-Fi connect with a wrong password, game and system updates (exit code 10).
    & $run -Fresh -NoBuild -Battery 23 -LastExit '{"id":"demo-runner","version":"1.2.0","code":134,"signal":null,"seconds":42.5}' -Script (
        "wait:300,shot:19-last-exit-code.png,confirm,menu,confirm,idle,down,confirm,wait:200,text:wrongpass,menu,wait:300,shot:20-wifi-connecting.png," +
        "idle,wait:100,shot:21-wifi-error.png,confirm,wait:100,up,wait:50,shot:22-wifi-connected-selected.png,back,back," +
        "triangle,idle,down,confirm,wait:100,confirm,wait:6000,shot:23-game-updated.png,up,confirm,wait:100,confirm,wait:5200,shot:24-system-updated.png,wait:3000")
    & $run -NoBuild -LastExit '{"id":"pixel-puzzle","version":"0.9.3","code":null,"signal":9,"seconds":605}' -Script "wait:300,shot:25-last-exit-signal.png"
    & $run -NoBuild -LastExit '{"id":"pixel-puzzle","version":"0.9.3","code":143,"signal":null,"seconds":605}' -Script "wait:300,shot:26-last-exit-home-normal.png"
    & $run -NoBuild -NoVolume -NtpSynced -Script "menu,wait:300,down,down,confirm,wait:100,shot:27-datetime-synced.png,confirm,down,confirm,wait:200,shot:28-volume-hardware.png"

    # The menu in every other palette.
    $config = Join-Path $env:TEMP 'oses-shell-dev/data/config/system.json'
    foreach ($p in 'mandarin', 'watermelon', 'sakura', 'grape', 'ocean', 'mint', 'retro', 'night') {
        [IO.File]::WriteAllText($config, "{ `"palette`": `"$p`" }")
        & $run -NoBuild -Script "wait:300,right,wait:400,shot:palette-$p.png"
    }

    $empty = Join-Path $env:TEMP 'oses-shell-empty'
    New-Item -ItemType Directory -Force (Join-Path $empty 'data/games') | Out-Null
    & (Join-Path $repo 'src/Oses.Shell/bin/Debug/net10.0/Oses.Shell.exe') --data (Join-Path $empty 'data') --run (Join-Path $empty 'run') --script "wait:300,shot:29-empty.png"
}
finally {
    Pop-Location
}
