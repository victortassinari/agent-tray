using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Something that Claude Code asked to do and that has no result yet.</summary>
internal sealed record PendingCall(string Tool, JsonElement Input, string Id = "")
{
    /// <summary>Half of an emoji is not a text that can be read: then nothing is known.</summary>
    public string Say(string name) { try { return Input.ValueKind == JsonValueKind.Object && Input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : ""; } catch (InvalidOperationException) { return ""; } }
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
                    if (Str("type") == "tool_use" && Str("id") is { } id && Str("name") is { } tool) open[id] = new(tool, b.TryGetProperty("input", out var i) ? i.Clone() : default, id);
                    else if (Str("type") == "tool_result" && Str("tool_use_id") is { } done) open.Remove(done);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { /* cut in the middle, or not a text */ }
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
            var lines = q.Seen.Select(l => Written().Match(l)).Where(m => m.Success).Select(m => (New: m.Groups[1].Success, Text: Bare(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))).Where(l => l.Text.Length > 0).ToList();
            // A command may be shown as a change in the file that it changes.
            if (all.Any(p => p.Tool is "Bash" or "PowerShell" && Bare(p.Say("command")).Contains(end[(end.LastIndexOf('/') + 1)..]))) return null;
            return Only(all.Where(p => p.Tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
                .Where(p => Bare(p.Say("file_path") + p.Say("notebook_path")).Replace('\\', '/') is var path && (path == end || path.EndsWith("/" + end.TrimStart('/'))))
                // The lines around a change are not in it, so only the new ones are looked for. A whole file has them all. Without any, nothing says that it is this one.
                .Where(p => (p.Tool == "Write" ? lines : [.. lines.Where(l => l.New)]) is { Count: > 0 } seen && Bare(p.Tool switch { "Write" => p.Say("content"), "Edit" => p.Say("new_string"), "NotebookEdit" => p.Say("new_source"), _ => "" }) is var written && seen.All(l => written.Contains(l.Text))));
        }
        var rule = q.Seen.FindLastIndex(l => l.Length >= 20 && l.All(c => c == '╌'));
        if (rule < 0) return null;
        var from = rule == 0 ? -1 : q.Seen.FindLastIndex(rule - 1, l => l.Length >= 20 && l.All(c => c == '╌'));
        var shown = Bare(string.Concat(q.Seen[(from + 1)..rule].Select(l => l.StartsWith(" │ ") ? l[3..] : l)));
        return Only(all.Where(p => p.Tool is "Bash" or "PowerShell" && Bare(p.Say("command")) is var c && (from >= 0 ? c == shown : shown.Length >= 20 && c.EndsWith(shown))));
    }

    /// <summary>The same for Codex and Qwen Code, that write what they ask to do in the record of the conversation before they ask.</summary>
    internal static List<PendingCall> Read(string cli, string file)
    {
        if (cli == "claude") return Read(file);
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        s.Position = Math.Max(0, s.Length - Most);
        using var reader = new StreamReader(s, Encoding.UTF8);
        var open = new Dictionary<string, PendingCall>();
        static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 2 || line[0] != '{') continue;
            try
            {
                using var j = JsonDocument.Parse(line);
                var e = j.RootElement;
                if (cli == "codex")
                {
                    if (Str(e, "type") is "turn_context") { open.Clear(); continue; } // another turn: what was cut is over
                    if (Str(e, "type") != "response_item" || !e.TryGetProperty("payload", out var p) || Str(p, "call_id") is not { } id || Str(p, "type") is not { } kind) continue;
                    if (kind.EndsWith("_output")) open.Remove(id);
                    else if (p.TryGetProperty("input", out var i) || p.TryGetProperty("arguments", out i)) open[id] = new(Str(p, "name") ?? kind, i.Clone(), id);
                }
                else if (cli == "qwen" && e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                {
                    if (Str(e, "provenance") == "real_user") open.Clear();
                    foreach (var part in parts.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                        if (part.TryGetProperty("functionCall", out var call) && Str(call, "id") is { } id) open[id] = new(Str(call, "name") ?? "", call.TryGetProperty("args", out var args) ? args.Clone() : default, id);
                        else if (part.TryGetProperty("functionResponse", out var back) && Str(back, "id") is { } done) open.Remove(done);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { /* cut in the middle, or not a text */ }
        }
        return [.. open.Values];
    }

    [GeneratedRegex(@"^\s*\d+\s*[+]?\s?")] private static partial Regex LineNumber();
    [GeneratedRegex(@"\*\*\* (?:Add|Update|Delete) File: ([^\n\\]+)")] private static partial Regex Patched();

    /// <summary>
    /// All of what Codex or Qwen Code asks to do when the screen cut it: the only thing that waits, when each line that is seen is in it. Null when that is not certain.
    /// </summary>
    internal static (string Text, string Id)? Whole(string cli, string screen, IReadOnlyList<PendingCall> all)
    {
        if (cli == "opencode") return OfOpenCode(screen, all);
        if (all is not [var one]) return null;
        var lines = screen.Split('\n').Select(l => l.Trim()).ToList();
        string text;
        List<string> seen;
        if (cli == "codex")
        {
            var raw = one.Input.ValueKind == JsonValueKind.String ? one.Input.GetString()! : one.Input.GetRawText();
            if (Patched().Matches(raw).Any(m => Secrets.IsFile(m.Groups[1].Value.Trim()))) return null;
            var at = lines.FindLastIndex(l => l.StartsWith("Would you like to ") || l.StartsWith("Do you want to ") || l.StartsWith("Allow "));
            if (at < 0) return null;
            var command = lines.FindIndex(at, l => l.StartsWith("$ "));
            var to = lines.FindIndex(at, l => l.StartsWith("Destination:"));
            if (command >= 0) seen = [lines[command][2..], .. lines.Skip(command + 1).TakeWhile(l => l.Length > 0 && !l.StartsWith("[…"))];
            else if (to >= 0)
            {
                // Only the change of a file is that, and of this file.
                var path = string.Concat(lines.Skip(to).TakeWhile(l => l.Length > 0))[12..].Trim().Replace('\\', '/');
                var files = Patched().Matches(raw).Select(m => m.Groups[1].Value.Trim().Replace('\\', '/').TrimStart('.').TrimStart('/')).Where(f => f.Length > 0).ToList();
                if (!raw.Contains("*** Begin Patch") || files.Count == 0 || !files.Any(f => path == f || path.EndsWith("/" + f) || path == "/" + f)) return null;
                seen = [files[0]];
            }
            else return null;
            text = $"{Secrets.Unmarked(one.Tool)}\n{Secrets.Unmarked(raw)}";
        }
        else
        {
            var at = lines.FindLastIndex(l => l.StartsWith("? ") && !l.StartsWith("? AskUser"));
            var end = at < 0 ? -1 : lines.FindIndex(at, l => l.StartsWith("› "));
            var hidden = at < 0 ? -1 : lines.FindIndex(at, l => l.Contains("lines hidden"));
            if (end < 0) return null;
            // After the lines comes a question, in the language of the person.
            var body = lines[((hidden < 0 ? at : hidden) + 1)..end].SkipWhile(l => l.Length == 0).ToList();
            var gap = body.FindLastIndex(l => l.EndsWith('?'));
            seen = [.. body[..Math.Max(0, gap)].Where(l => l.Length > 0).Select(l => LineNumber().Replace(l, ""))];
            var keeps = one.Say("file_path") is { Length: > 0 } file && Secrets.IsFile(file);
            text = Questions.Describe(keeps ? "Write" : one.Tool, one.Input);
            if (keeps) return null;
        }
        var whole = Letters(text);
        return seen.Any(l => Letters(l).Length > 0) && seen.All(l => whole.Contains(Letters(l))) ? (text, one.Id) : null;
    }

    [GeneratedRegex(@"^\s*\d+\s+[+-]\s(.*)$")] private static partial Regex Changed();

    /// <summary>opencode shows how the command begins, or which file and how the change begins. An assistant that it started has its own record: then none, or more than one, is like it.</summary>
    private static (string Text, string Id)? OfOpenCode(string screen, IReadOnlyList<PendingCall> all)
    {
        var lines = screen.Split('\n').Where(l => l.TrimStart().StartsWith('┃')).Select(l => l.TrimStart()[1..].TrimEnd('▀', '█', '▄', ' ', '\r')).ToList();
        var at = lines.FindLastIndex(l => l.Trim() == "△ Permission required");
        var end = at < 0 ? -1 : lines.FindIndex(at, l => l.TrimStart().StartsWith("Allow once "));
        if (end < 0) return null;
        var body = lines[(at + 1)..end];
        var from = body.FindIndex(l => l.TrimStart().StartsWith("$ "));
        var like = new List<PendingCall>();
        if (from >= 0)
        {
            var begins = string.Concat(body[from..].Select((l, i) => i == 0 ? l.TrimStart()[2..] : l).Select(Letters));
            like = [.. all.Where(c => c.Tool is "shell" or "bash" && begins.Length > 0 && c.Say("command") is { } command && Letters(command).StartsWith(begins))];
        }
        else if (body.Find(l => l.TrimStart().StartsWith("→ Edit ")) is { } title)
        {
            var name = title.Trim()[7..].Replace('\\', '/');
            name = name[(name.LastIndexOf('/') + 1)..];
            var seen = body.Select(l => Changed().Match(l)).Where(m => m.Success).Select(m => Letters(m.Groups[1].Value)).ToList();
            like = [.. all.Where(c => c.Tool is "edit" or "write" && (c.Say("filePath") is { Length: > 0 } f ? f : c.Say("path")) is { Length: > 0 } path && path.Replace('\\', '/') is var p && (p == name || p.EndsWith("/" + name)) && !Secrets.IsFile(p)
                && seen.Any(l => l.Length > 0) && Letters(Questions.Describe("x", c.Input)) is var whole
                    // A change may begin in the middle of a line, and the screen shows all of the line.
                    && (seen.All(whole.Contains) || c.Say("newString") is { } put && Letters(put) is { Length: > 0 } letters && string.Concat(seen).Contains(letters)))];
        }
        return like is [var one] ? (Questions.Describe(one.Tool, one.Input), one.Id) : null;
    }

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    /// <summary>What a list asks, in full, and which call it is: every question with every option, or the plan. What is on the screen has to be in it.</summary>
    internal static (string Text, string Id)? Of(ScreenChoice c, IReadOnlyList<PendingCall> all)
    {
        try { return Full(c, all) is { Length: > 0 } text ? (text, all.First(p => p.Tool == (c.Kind == ChoiceKind.Plan ? "ExitPlanMode" : "AskUserQuestion")).Id) : null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string? Full(ScreenChoice c, IReadOnlyList<PendingCall> all)
    {
        if (c.Kind == ChoiceKind.Other || all.Where(p => p.Tool == (c.Kind == ChoiceKind.Plan ? "ExitPlanMode" : "AskUserQuestion")).ToList() is not [var one]) return null;
        if (c.Kind == ChoiceKind.Plan)
        {
            var plan = one.Say("plan");
            var shown = c.Text.Split('\n', Secrets.Broken).Where(l => l.Trim() is not ("Ready to code?" or "Here is Claude's plan:" or "Would you like to proceed?")).Select(Letters).Where(l => l.Length > 0).ToList();
            return shown.Count > 0 && Letters(plan) is var whole && shown.All(whole.Contains) ? Secrets.Unmarked(plan) : null;
        }
        if (!one.Input.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) return null;
        var text = new StringBuilder();
        var screen = Letters(c.Text);
        if (!questions.EnumerateArray().Any(q => q.ValueKind == JsonValueKind.Object && q.TryGetProperty("question", out var v) && v.ValueKind == JsonValueKind.String && Letters(v.GetString()!) is { Length: > 0 } asked && screen.Contains(asked))) return null;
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
