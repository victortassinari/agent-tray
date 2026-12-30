<#
Installs or updates Agent Tray for this user, without administrator rights.
  -NoStartup   does not start it with Windows
  -Uninstall   removes the program and keeps your agents, sessions and settings
Run from a release folder it copies the programs; run from the source code it builds them first.
#>
param([switch]$NoStartup, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\AgentTray'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Agent Tray.lnk'

function Stop-Tray {
    $atray = Join-Path $target 'atray.exe'
    # Through cmd: in Windows PowerShell, "it is not running" would stop this script.
    if (Test-Path $atray) { cmd /d /c "`"$atray`" quit >nul 2>nul" }
    $mine = { Get-Process AgentTray, AgentTray.Window, atray -ErrorAction Ignore | Where-Object { $_.Path -and $_.Path.StartsWith("$target\") } }
    for ($i = 0; $i -lt 20 -and (& $mine); $i++) { Start-Sleep -Milliseconds 250 }
    # The window does not end with the icon, and an open program cannot be replaced.
    foreach ($p in @(& $mine)) { Stop-Process $p -Force -ErrorAction Ignore; [void]$p.WaitForExit(5000) }
}

if ($Uninstall) {
    Stop-Tray
    Remove-ItemProperty $run AgentTray -ErrorAction Ignore
    Remove-Item $link -ErrorAction Ignore
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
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
Stop-Tray
if (Test-Path $target) { Remove-Item $target -Recurse -Force } # the program only: your data is in another folder
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$from\*" $target -Recurse -Force

$exe = Join-Path $target 'AgentTray.exe'
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = $exe
$s.WorkingDirectory = $target
$s.Save()
if (-not $NoStartup) { if (-not (Test-Path $run)) { New-Item $run | Out-Null }; Set-ItemProperty $run AgentTray "`"$exe`" --quiet" }
$path = [Environment]::GetEnvironmentVariable('Path', 'User')
if (($path -split ';') -notcontains $target) { [Environment]::SetEnvironmentVariable('Path', "$($path.TrimEnd(';'));$target", 'User') }
Start-Process $exe -ArgumentList '--quiet' -WorkingDirectory $target
"Agent Tray is running: look for the purple icon next to the clock. In a new terminal, 'atray help' shows the commands."
