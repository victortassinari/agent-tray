# Opens the window with invented agents and terminals, for screenshots. It does not touch the real Agent Tray or its data.
param([string]$Program = (Join-Path $PSScriptRoot '..\dist\AgentTray\AgentTray.Window.exe'), [string]$Language = 'en', [string]$Theme = 'dark')
$env:AGENT_TRAY_HOME = Join-Path ([IO.Path]::GetTempPath()) 'agent-tray-demo'
$hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($env:AGENT_TRAY_HOME.ToLowerInvariant()))
$key = [Convert]::ToHexString($hash).ToLowerInvariant().Substring(0, 12)
$name = "agent-tray-$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)-$key"

function Item($id, $kind, $name, $group, $cli, $model, $status, $detail, $folder, $more = @{}) {
    @{ id = $id; kind = $kind; name = $name; group = $group; cli = $cli; model = $model; status = $status; detail = $detail; folder = $folder; saved = $true; managed = $true } + $more
}
$state = @{
    items = @(
        Item 'home' agent 'Home assistant' 'Personal' claude sonnet working 'Reading the calendar' 'C:\Users\you\agents\home' @{ hasInbox = $true; hasBrowser = $true }
        Item 'reviewer' agent 'Code reviewer' 'Shop' codex 'gpt-5-codex' idle 'Reviews every pull request of the shop' 'C:\Users\you\agents\reviewer'
        Item 'a1b2c3' terminal 'Shop checkout' 'Shop' claude opus waiting '' 'C:\code\shop' @{ memoryMb = 312; openAtStartup = $true }
        Item 'd4e5f6' terminal 'Shop API' 'Shop' opencode $null working '' 'C:\code\shop-api' @{ memoryMb = 188; visible = $true }
        Item 'a7b8c9' terminal 'Blog' 'Personal' grok $null idle '' 'C:\code\blog' @{ memoryMb = 141 }
        Item 'd0e1f2' terminal 'Taxes' 'Personal' claude $null closed '' 'C:\Users\you\Documents\taxes'
    )
    settings = @{ agentsFolder = 'C:\Users\you\agents'; courierFolder = ''; restoreSessions = $true; restoreHidden = $true; theme = $Theme; language = $Language
        groups = @(@{ name = 'Personal'; color = '#7C4DFF'; folders = @() }, @{ name = 'Shop'; color = '#00BFA5'; folders = @('C:\code\shop*'); browser = @{ enabled = $true } }) }
    clis = @('claude', 'codex', 'opencode', 'grok'); startsWithWindows = $true; inboxProblem = ''
}
$at = [DateTimeOffset]::Now
$agent = @{
    ok = $true; id = 'C:\Users\you\agents\home'; agent = @{ name = 'Home assistant'; cli = 'claude'; model = 'sonnet' }
    activity = @(
        @{ at = $at.AddMinutes(-9).ToString('o'); kind = 'in'; text = 'Which day does the plumber come?' }
        @{ at = $at.AddMinutes(-9).ToString('o'); kind = 'out'; text = 'Thursday, between 9 and 11. I can remind you the day before.' }
        @{ at = $at.AddMinutes(-1).ToString('o'); kind = 'in'; text = 'Yes, and tell me what else is on that morning' }
        @{ at = $at.ToString('o'); kind = 'tool'; text = 'Reading the calendar' }
    )
}
$window = Start-Process $Program -PassThru
while (-not $window.HasExited) {
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($name, 'InOut', 1, 'Byte', 'Asynchronous, CurrentUserOnly')
    $wait = $pipe.WaitForConnectionAsync()
    while (-not $wait.Wait(300)) { if ($window.HasExited) { return } }
    $line = [IO.StreamReader]::new($pipe).ReadLine()
    $answer = if ($line -match '"command":"agent"') { $agent } else { @{ ok = $true; state = $state } }
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $answer -Depth 9 -Compress) + "`n")
    try { $pipe.Write($bytes); $pipe.WaitForPipeDrain() } catch [IO.IOException] { } finally { $pipe.Dispose() }
}
