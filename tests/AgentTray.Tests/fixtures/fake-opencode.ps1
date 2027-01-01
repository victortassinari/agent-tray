# Speaks like `opencode run --format json`, which stays after its answer while a command of it goes on in the background.
function Say($o) { $o.sessionID = 'fake'; [Console]::Out.WriteLine(($o | ConvertTo-Json -Compress -Depth 9)); [Console]::Out.Flush() }
function Answer($text) { Say @{ type = 'step_start' }; Say @{ type = 'text'; part = @{ text = $text } }; Say @{ type = 'step_finish'; part = @{ reason = 'stop' } } }
$text = [Console]::In.ReadToEnd().Trim()
Answer "answer to $text"
if ($text -match 'never ends') { Say @{ type = 'background_wait' }; Start-Sleep 60 }
if ($text -match 'ends soon') { Say @{ type = 'background_wait' }; Start-Sleep 1; Answer 'its news' }
