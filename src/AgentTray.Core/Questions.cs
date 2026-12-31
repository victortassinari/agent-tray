using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTray.Core;

/// <summary>What Claude Code asks while it runs without a screen, one line of JSON each, and the answers it takes back by the same id.</summary>
internal sealed class Questions(Agent agent, StreamWriter input, Task begun, CancellationToken end)
{
    private readonly SemaphoreSlim _writing = new(1);
    private readonly Dictionary<string, CancellationTokenSource> _open = [];
    private bool _closed, _answered;
    private int _turn, _helpers;
    /// <summary>Whether nothing else is to be said to it. Asked right before the input closes, and from then on nothing is.</summary>
    internal Func<bool> Over { get; init; } = () => true;
    /// <summary>Who is behind what it does now, for the owner to read.</summary>
    internal Func<string> Origin { get; init; } = () => "";
    /// <summary>Something that it started goes on after its turn: a helper, or a command in the background.</summary>
    public bool Behind => _helpers > 0;
    /// <summary>How long a new turn may take to begin after the last helper ended.</summary>
    internal TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>True when the line was one of these.</summary>
    public bool Take(JsonElement e)
    {
        static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var id = Str(e, "request_id") ?? "";
        switch (Str(e, "type"))
        {
            case "control_cancel_request":
                lock (_open) if (_open.TryGetValue(id, out var gone)) gone.Cancel();
                return true;
            case "control_request":
                if (!e.TryGetProperty("request", out var r) || Str(r, "subtype") != "can_use_tool" || Str(r, "tool_name") is not { } tool)
                {
                    _ = Write(new() { ["subtype"] = "error", ["request_id"] = id, ["error"] = "Not supported here." });
                    return true;
                }
                var asked = r.TryGetProperty("input", out var i) ? i.Clone() : default;
                var one = CancellationTokenSource.CreateLinkedTokenSource(end);
                lock (_open) _open[id] = one;
                _ = Task.Run(() => Answer(id, tool, asked, one));
                return true;
            case "system" when Str(e, "subtype") == "init": _turn++; return false;
            case "system" when Str(e, "subtype") == "background_tasks_changed" && e.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array:
                // The program does not end while there is one, so the input stays open: with it closed, what arrives would wait for that end.
                _helpers = tasks.EnumerateArray().Count(t => !(t.TryGetProperty("ambient", out var ambient) && ambient.ValueKind == JsonValueKind.True));
                if (_helpers == 0 && _answered)
                {
                    var turn = _turn;
                    _ = Task.Run(async () => { await Task.Delay(Quiet, CancellationToken.None); if (turn == _turn) await Close(); });
                }
                return false;
            default: return false;
        }
    }

    /// <summary>A turn ended. A helper that still works behind may need an approval, so the input only closes after the last one.</summary>
    public Task Answered()
    {
        _answered = true;
        return _helpers == 0 ? Close() : Task.CompletedTask;
    }

    private async Task Answer(string id, string tool, JsonElement asked, CancellationTokenSource one)
    {
        // It is not something to approve: there is nobody at a screen to choose.
        string? why = tool == "AskUserQuestion" ? "Nobody can choose here. Write the question in your final answer instead." : "It was not approved.";
        try
        {
            if (tool != "AskUserQuestion")
            {
                agent.Note("info", $"Waiting for approval: {tool}");
                why = await agent.Approve!(Describe(tool, asked), Origin(), one.Token);
                agent.Note("info", why is null ? $"Approved: {tool}" : $"Not approved: {tool}. {why}");
            }
        }
        catch (Exception e) { agent.Note("error", $"approval: {e.Message}"); }
        lock (_open) _open.Remove(id);
        if (one.IsCancellationRequested) return; // it no longer waits for this one
        await Write(new()
        {
            ["subtype"] = "success", ["request_id"] = id,
            // The same input that was shown, and no rule for the next time.
            ["response"] = why is null ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = JsonNode.Parse(asked.ValueKind == JsonValueKind.Object ? asked.GetRawText() : "{}") }
                : new JsonObject { ["behavior"] = "deny", ["message"] = why },
        });
    }

    private async Task Write(JsonObject response)
    {
        await Send(new JsonObject { ["type"] = "control_response", ["response"] = response }.ToJsonString() + "\n");
    }

    /// <summary>False when it no longer takes anything.</summary>
    internal async Task<bool> Send(string line)
    {
        await begun;
        await _writing.WaitAsync(CancellationToken.None);
        try { if (_closed) return false; await input.WriteAsync(line); await input.FlushAsync(CancellationToken.None); return true; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return false; /* it ended */ }
        finally { _writing.Release(); }
    }

    /// <summary>Without more input, the program ends.</summary>
    private async Task Close()
    {
        await begun;
        await _writing.WaitAsync(CancellationToken.None);
        try { if (!_closed && Over()) { _closed = true; input.Close(); } }
        catch (IOException) { }
        finally { _writing.Release(); }
    }

    /// <summary>What it wants to do, for the owner to read. All of it: nobody says yes to what they did not see. Only the content of a file that is made to keep passwords is hidden, and then there is no yes.</summary>
    internal static string Describe(string tool, JsonElement input)
    {
        var text = new StringBuilder(Secrets.Unmarked(tool));
        if (input.ValueKind != JsonValueKind.Object) return text.ToString();
        var keeps = tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit" && input.EnumerateObject().Any(p => p.Name.EndsWith("_path") && p.Value.ValueKind == JsonValueKind.String && Secrets.IsFile(p.Value.GetString()!));
        foreach (var p in input.EnumerateObject().Where(p => p.Name != "description" || tool is not ("Bash" or "PowerShell")))
        {
            var value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
            text.Append('\n').Append(Secrets.Unmarked(p.Name)).Append(": ").Append(Secrets.IsName(p.Name) ? Secrets.Hidden.ToString()
                : keeps && !p.Name.EndsWith("_path") ? Secrets.Hidden.ToString() : (value.Contains('\n') ? "\n" : "") + Secrets.Unmarked(value));
        }
        return text.ToString();
    }
}
