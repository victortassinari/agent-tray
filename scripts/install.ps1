<#
Installs or updates Agent Tray for this user, without administrator rights.
  -NoStartup   does not start it with Windows
  -Uninstall   removes the program and keeps your agents, sessions and settings
Run from a release folder it copies the programs; run from the source code it builds them first.
Everything is made ready in a folder beside: if something fails on the way, the version that was there stays.
#>
param([switch]$NoStartup, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\AgentTray'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Agent Tray.lnk'
$new = "$target.new"
$old = "$target.old"

function Get-Mine([string[]]$Name) {
    Get-Process $Name -ErrorAction Ignore | Where-Object { $_.Path -and $_.Path.StartsWith("$target\", [StringComparison]::OrdinalIgnoreCase) }
}

# Asks it to end, and says whether it was running. It is never ended by force without having accepted: it may have a reason to refuse.
function Stop-Tray {
    $atray = Join-Path $target 'atray.exe'
    $said = 2
    # Through cmd: in Windows PowerShell, "it is not running" would stop this script.
    if (Test-Path $atray) { cmd /d /c "`"$atray`" quit >nul 2>nul"; $said = $LASTEXITCODE }
    if ($said -eq 1) { throw 'Agent Tray refused to end, and nothing was changed. If this runs in a terminal of an agent, run it in one that you opened yourself; or quit Agent Tray in the menu of its icon and run this again.' }
    if ($said -ne 0 -and (Get-Mine 'AgentTray')) { throw 'Agent Tray is running and did not answer, and nothing was changed. Quit it in the menu of its icon and run this again.' }
    # It shows the hidden terminals again before it ends.
    for ($i = 0; $i -lt 80 -and (Get-Mine 'AgentTray'); $i++) { Start-Sleep -Milliseconds 250 }
    # The window does not end with the icon, and an open program cannot be replaced.
    foreach ($p in @(Get-Mine 'AgentTray', 'AgentTray.Window', 'AgentTray.Web', 'atray')) { Stop-Process $p -Force -ErrorAction Ignore; [void]$p.WaitForExit(5000) }
    $said -eq 0
}

# An antivirus may hold a file for a moment.
function Move-Folder([string]$From, [string]$To) {
    for ($i = 0; ; $i++) {
        try { [IO.Directory]::Move($From, $To); return } catch { if ($i -ge 20) { throw }; Start-Sleep -Milliseconds 250 }
    }
}

# An earlier run was cut between the two moves.
if ((Test-Path $old) -and -not (Test-Path $target)) { Move-Folder $old $target }

if ($Uninstall) {
    [void](Stop-Tray)
    Remove-ItemProperty $run AgentTray -ErrorAction Ignore
    Remove-Item $link -ErrorAction Ignore
    foreach ($folder in $target, $new, $old) { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }
    $path = [Environment]::GetEnvironmentVariable('Path', 'User')
    [Environment]::SetEnvironmentVariable('Path', (($path -split ';' | Where-Object { $_ -and $_ -ne $target }) -join ';'), 'User')
    "Removed. Your data is still in $env:LOCALAPPDATA\AgentTray and in your agents folder."
    return
}

if (-not (dotnet --list-runtimes 2>$null | Select-String 'Microsoft.NETCore.App 10\.')) {
    throw 'Install the .NET 10 Runtime first: https://dotnet.microsoft.com/download/dotnet/10.0'
}
$from = Split-Path $PSScriptRoot
if (-not (Test-Path (Join-Path $from 'AgentTray.exe'))) {
    $from = Join-Path $from 'dist\AgentTray'
    & (Join-Path $PSScriptRoot 'publish.ps1') -Output $from
}
foreach ($folder in $new, $old) { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }
New-Item -ItemType Directory -Force $new | Out-Null
Copy-Item "$from\*" $new -Recurse -Force
foreach ($p in 'AgentTray.exe', 'AgentTray.Window.exe', 'AgentTray.Web.exe', 'atray.exe') { if (-not (Test-Path (Join-Path $new $p))) { throw "$p is missing in $from. Nothing was changed." } }

# Up to here the version in use was not touched. The program only: your data is in another folder.
$exe = Join-Path $target 'AgentTray.exe'
$running = Stop-Tray
try {
    if (Test-Path $target) { Move-Folder $target $old }
    Move-Folder $new $target
    Start-Process $exe -ArgumentList '--quiet' -WorkingDirectory $target
}
catch {
    $why = $_
    if (Test-Path $old) {
        if (Test-Path $target) { Move-Folder $target $new }
        Move-Folder $old $target
    }
    if ($running -and (Test-Path $exe)) { Start-Process $exe -ArgumentList '--quiet' -WorkingDirectory $target }
    throw "The new version could not take the place of the one that was there, which stays. Close what uses $target and run this again. $why"
}
Remove-Item $old -Recurse -Force -ErrorAction Ignore

$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = $exe
$s.WorkingDirectory = $target
$s.Save()
if (-not $NoStartup) { if (-not (Test-Path $run)) { New-Item $run | Out-Null }; Set-ItemProperty $run AgentTray "`"$exe`" --quiet" }
$path = [Environment]::GetEnvironmentVariable('Path', 'User')
if (($path -split ';') -notcontains $target) { [Environment]::SetEnvironmentVariable('Path', "$($path.TrimEnd(';'));$target", 'User') }
"Agent Tray is running: look for the blue icon next to the clock. In a new terminal, 'atray help' shows the commands, and 'atray skill install' teaches them to your agents."
