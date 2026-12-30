# Builds the three programs into one folder: dist\AgentTray, or -Output.
param([string]$Output = (Join-Path $PSScriptRoot '..\dist\AgentTray'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
foreach ($p in 'AgentTray', 'AgentTray.Cli', 'AgentTray.Window') {
    dotnet publish (Join-Path $root "src\$p") -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:DebugType=none -m:2 -v:q --nologo -o $Output
    if ($LASTEXITCODE) { throw "$p did not build." }
}
Copy-Item (Join-Path $root 'LICENSE') $Output -ErrorAction Ignore
