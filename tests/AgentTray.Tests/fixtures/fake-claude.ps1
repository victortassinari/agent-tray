# Speaks like `claude -p --input-format stream-json`: what each message asks for is in its own words.
$in = [Console]::In; $out = [Console]::Out
function Say($o) { $o.session_id = 'fake'; $out.WriteLine(($o | ConvertTo-Json -Compress -Depth 9)); $out.Flush() }
function Take($line) { $t = ($line | ConvertFrom-Json).message.content; Say @{ type = 'user'; isReplay = $true; message = @{ role = 'user'; content = $t } }; $t }
function Tasks([string[]]$types) { Say @{ type = 'system'; subtype = 'background_tasks_changed'; tasks = @($types | Where-Object { $_ } | ForEach-Object { @{ task_type = $_ } }) } }
while ($null -ne ($line = $in.ReadLine())) {
    Say @{ type = 'system'; subtype = 'init' }
    $text = Take $line
    if ($text -match 'long step') {
        # It only goes on after another message arrives in the middle: without one, it would wait forever.
        Say @{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; name = 'Bash' }) } }
        $more = Take $in.ReadLine()
        Say @{ type = 'result'; result = "both: $more" }
    }
    elseif ($text -match 'always fills' -or ($text -match 'fills up' -and $text -notmatch 'this is a new one')) {
        Say @{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; name = 'Read' }) } }
        Say @{ type = 'result'; is_error = $true; result = 'Autocompact is thrashing: the context refilled to the limit within 3 turns of the previous compact, 3 times in a row.' }
    }
    elseif ($text -match 'breaks') { Say @{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; name = 'Read' }) } }; Say @{ type = 'result'; is_error = $true; result = 'API Error: something odd' } }
    elseif ($text -match 'start helper') { Tasks 'local_agent'; Say @{ type = 'result'; result = 'started' } }
    elseif ($text -match 'end helper') { Tasks @(); Say @{ type = 'result'; result = 'helper ended' }; Say @{ type = 'result'; result = 'its news' } }
    elseif ($text -match 'spend') { Say @{ type = 'result'; result = 'spent'; usage = @{ input_tokens = 2500; output_tokens = 2500 } } }
    elseif ($text -match 'three seconds') { Say @{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; name = 'Bash' }) } }; Start-Sleep 3; Say @{ type = 'result'; result = 'rested'; usage = @{ input_tokens = 10 } } }
    elseif ($text -match 'heavy') { Say @{ type = 'assistant'; message = @{ model = 'm'; content = @(@{ type = 'text'; text = 'ok' }); usage = @{ input_tokens = 2; cache_read_input_tokens = 120000 } } }; Say @{ type = 'result'; result = 'ok'; modelUsage = @{ m = @{ contextWindow = 200000 } } } }
    elseif ($text -match 'freeze') { Say @{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; name = 'Bash' }) } }; Start-Sleep 60 }
    else { Say @{ type = 'result'; result = "answer to $text"; usage = @{ input_tokens = 10 } } }
}
