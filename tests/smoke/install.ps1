<#
Installs, updates, fails on the way and uninstalls, for real. It changes the programs of whoever runs it: only for a machine that is thrown away, like the ones
of GitHub Actions.
#>
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for a machine that is thrown away.' }
$target = Join-Path $env:LOCALAPPDATA 'Programs\AgentTray'
$atray = Join-Path $target 'atray.exe'
$scripts = Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'dist\AgentTray\scripts'

function Assert([bool]$Is, [string]$What) { if (-not $Is) { throw "FAILED: $What" }; "ok: $What" }
function Get-Tray { Get-Process AgentTray -ErrorAction Ignore | Where-Object { $_.Path -and $_.Path.StartsWith("$target\", [StringComparison]::OrdinalIgnoreCase) } }
function Test-Answers {
    for ($i = 0; $i -lt 40; $i++) { cmd /d /c "`"$atray`" status >nul 2>nul"; if ($LASTEXITCODE -eq 0) { return $true }; Start-Sleep -Milliseconds 500 }
    $false
}
function Install([string]$Shell) { & $Shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'install.ps1') 2>&1 | Out-Host; $LASTEXITCODE -eq 0 }

# As in a release: the script beside the programs, so that nothing is built again.
& (Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'scripts\publish.ps1')
New-Item -ItemType Directory -Force $scripts | Out-Null
Copy-Item (Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'scripts\install.ps1') $scripts

Assert (Install 'powershell') 'it installs, in Windows PowerShell'
Assert (Test-Answers) 'it answers'
$first = (Get-Tray).Id

Assert (Install 'pwsh') 'it updates, in PowerShell 7'
Assert (Test-Answers) 'the new one answers'
Assert (@(Get-Tray).Count -eq 1 -and (Get-Tray).Id -ne $first) 'only the new one runs'
Assert (-not (Test-Path "$target.old") -and -not (Test-Path "$target.new")) 'nothing is left beside it'

# A program with its folder there: the folder cannot be moved.
$holds = Start-Process cmd -ArgumentList '/k' -WorkingDirectory $target -WindowStyle Hidden -PassThru
try { Assert (-not (Install 'pwsh')) 'an update that cannot take the place says so' }
finally { Stop-Process $holds -Force; $holds.WaitForExit() }
Assert (Test-Path (Join-Path $target 'AgentTray.exe')) 'the version that was there stays'
Assert (Test-Answers) 'and runs again'

& (Join-Path $scripts 'install.ps1') -Uninstall
Assert (-not (Test-Path $target) -and -not (Get-Tray)) 'it uninstalls'
