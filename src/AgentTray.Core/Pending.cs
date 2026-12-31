using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Something that Claude Code asked to do and that has no result yet.</summary>
internal sealed record PendingCall(string Tool, JsonElement Input)
{
    public string Say(string name) => Input.ValueKind == JsonValueKind.Object && Input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}

/// <summary>
/// What is waiting, from the record of the conversation: it is written before the question appears, and whole, while the screen may show only a part. What is
/// on the screen says which one it is. When that is not certain, there is none.
/// </summary>
internal static partial class Pending
{
    private const int Most = 8 << 20;

    /// <summary>The ones of a conversation and of its helpers.</summary>
    internal static List<PendingCall> Read(string file)
    {
        var r = In(file, true);
        var helpers = Path.Combine(Path.ChangeExtension(file, null), "subagents");
        if (Directory.Exists(helpers))
            foreach (var f in new DirectoryInfo(helpers).EnumerateFiles("*.jsonl").Where(f => f.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)).OrderByDescending(f => f.LastWriteTimeUtc).Take(50)) r.AddRange(In(f.FullName, false));
        return r;
    }

    private static List<PendingCall> In(string file, bool main)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        s.Position = Math.Max(0, s.Length - Most);
        using var reader = new StreamReader(s, Encoding.UTF8);
        var open = new Dictionary<string, PendingCall>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 2 || line[0] != '{' || !line.Contains("\"message\"")) continue;
            try
            {
                using var j = JsonDocument.Parse(line);
                var e = j.RootElement;
                if (main && e.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) continue;
                if (!e.TryGetProperty("type", out var type) || !e.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("content", out var c)) continue;
                // What was cut by the person never gets a result: with their next words it is over.
                if (c.ValueKind == JsonValueKind.String) { if (type.ValueEquals("user")) open.Clear(); continue; }
                if (c.ValueKind != JsonValueKind.Array) continue;
                foreach (var b in c.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object))
                {
                    string? Str(string n) => b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    if (Str("type") == "tool_use" && Str("id") is { } id && Str("name") is { } tool) open[id] = new(tool, b.TryGetProperty("input", out var i) ? i.Clone() : default);
                    else if (Str("type") == "tool_result" && Str("tool_use_id") is { } done) open.Remove(done);
                }
            }
            catch (JsonException) { /* cut in the middle */ }
        }
        return [.. open.Values];
    }

    private static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    [GeneratedRegex(@"^\s*\d+ (?:\+(.*)|([^-+].*))$")] private static partial Regex Written();

    /// <summary>The one that this permission is about, or null when it is not certain.</summary>
    internal static PendingCall? Of(ScreenQuestion q, IReadOnlyList<PendingCall> all)
    {
        PendingCall? Only(IEnumerable<PendingCall> which) => which.DistinctBy(p => p.Tool + "\n" + p.Input.GetRawText()).Take(2).ToList() is [var one] ? one : null;
        if (q.Trust) return null;
        if (q.File is { } name)
        {
            var end = Bare(name).Replace('\\', '/');
            var lines = q.Seen.Select(l => Written().Match(l)).Where(m => m.Success).Select(m => Bare(m.Groups[1].Success ? m.Groups[1].Value : q.Whole ? "" : m.Groups[2].Value)).Where(l => l.Length > 0).ToList();
            return Only(all.Where(p => p.Tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
                .Where(p => Bare(p.Say("file_path") + p.Say("notebook_path")).Replace('\\', '/') is var path && (path == end || path.EndsWith("/" + end.TrimStart('/'))))
                // The lines around a change are not in it, so only the new ones are looked for. A whole file has them all.
                .Where(p => p.Tool != "Write" || Bare(p.Say("content")) is var content && lines.All(content.Contains)));
        }
        var rule = q.Seen.FindLastIndex(l => l.Length >= 20 && l.All(c => c == '╌'));
        if (rule < 0) return null;
        var from = rule == 0 ? -1 : q.Seen.FindLastIndex(rule - 1, l => l.Length >= 20 && l.All(c => c == '╌'));
        var shown = Bare(string.Concat(q.Seen[(from + 1)..rule].Select(l => l.StartsWith(" │ ") ? l[3..] : l)));
        var commands = all.Where(p => p.Tool is "Bash" or "PowerShell").ToList();
        if (commands.Count > 0 && Only(commands.Where(p => Bare(p.Say("command")) is var c && (from >= 0 ? c == shown : shown.Length >= 20 && c.EndsWith(shown)))) is { } command) return command;
        // With only one thing waiting, that is what it asks about.
        return all is [var only] && only.Tool is not ("Bash" or "PowerShell" or "AskUserQuestion" or "ExitPlanMode") ? only : null;
    }

    /// <summary>What a list asks, in full: every question with every option, or the plan.</summary>
    internal static string? Of(ScreenChoice c, IReadOnlyList<PendingCall> all)
    {
        if (c.Kind == ChoiceKind.Other || all.Where(p => p.Tool == (c.Kind == ChoiceKind.Plan ? "ExitPlanMode" : "AskUserQuestion")).ToList() is not [var one]) return null;
        if (c.Kind == ChoiceKind.Plan) return one.Say("plan") is { Length: > 0 } plan ? Secrets.Unmarked(plan) : null;
        if (!one.Input.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) return null;
        var text = new StringBuilder();
        foreach (var q in questions.EnumerateArray())
        {
            string Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var many = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("multiSelect", out var x) && x.ValueKind == JsonValueKind.True;
            text.Append(text.Length > 0 ? "\n\n" : "").Append(Str(q, "question")).Append(many ? Texts.T(" (more than one may be chosen)", " (pode escolher mais de uma)") : "");
            // With one simple question, the options come right after, with their numbers.
            if (questions.GetArrayLength() == 1 && !many && c.Whole) continue;
            if (q.ValueKind == JsonValueKind.Object && q.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
                foreach (var o in options.EnumerateArray()) text.Append("\n- ").Append(Str(o, "label")).Append(Str(o, "description") is { Length: > 0 } about ? ": " + about : "");
        }
        return Secrets.Unmarked(text.ToString());
    }
}
