# Windows: builds the programs into one folder: dist\AgentTray, or -Output.
param([string]$Output = (Join-Path $PSScriptRoot '..\dist\AgentTray'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if ((Test-Path $Output) -and (Get-ChildItem $Output -Force)) {
    if (-not (Test-Path (Join-Path $Output 'AgentTray.exe'))) { throw "$Output has something else in it. Choose another folder." }
    Remove-Item $Output -Recurse -Force
}
foreach ($p in 'AgentTray', 'AgentTray.Cli', 'AgentTray.Window') {
    dotnet publish (Join-Path $root "src\$p") -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:DebugType=none -m:2 -v:q --nologo -o $Output
    if ($LASTEXITCODE) { throw "$p did not build." }
}
# The panel needs ASP.NET, which few people have: it carries its own, in one file.
dotnet publish (Join-Path $root 'src\AgentTray.Web') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -m:2 -v:q --nologo -o $Output
if ($LASTEXITCODE) { throw 'AgentTray.Web did not build.' }
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-LICENSES.md') $Output
Remove-Item (Join-Path $Output '*.pdb')
