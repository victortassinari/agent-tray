# Codex, as Agent Tray sees it: says in which folder it is, and keeps its conversation there. It only resumes one that it has.
param([string]$resume)
$null = [Console]::In.ReadToEnd()
$own = Join-Path $env:CODEX_HOME 'conversation'
if ($resume -and (-not (Test-Path $own) -or (Get-Content $own) -ne $resume)) { '{"type":"turn.failed","error":{"message":"no rollout found for thread id"}}'; exit 1 }
if (-not $resume) { $resume = [guid]::NewGuid().ToString(); Set-Content $own $resume }
'{"type":"thread.started","thread_id":"' + $resume + '"}'
'{"type":"item.completed","item":{"type":"agent_message","text":"' + (Split-Path $env:CODEX_HOME -Leaf) + ' ' + $resume + '"}}'
'{"type":"turn.completed","usage":{"input_tokens":1,"output_tokens":1}}'
