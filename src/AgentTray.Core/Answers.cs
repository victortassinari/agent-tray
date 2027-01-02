using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// The last thing a CLI said, from what it records on disk. Only what came after the message with a given text counts, so an old answer never passes for
/// a new one. Null when it is not there: not written yet, or a CLI whose record cannot be read (Antigravity).
/// </summary>
public sealed class Answers(string? home = null)
{
    private readonly string _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly Conversations _conversations = new(home);
    private readonly Lock _lock = new();

    /// <summary>
    /// The answer to a message typed in a terminal. With two terminals of one CLI in one folder, which conversation is in each is a guess, so the message
    /// is looked for in the others too.
    /// </summary>
    internal string? To(LiveSession l, string typed, DateTime when)
    {
        if (Last(l.Cli, l.SessionId, typed, l.ConfigFolder) is { } found) return found;
        if (l.Cli is not ("codex" or "opencode")) return null;
        List<string> others;
        lock (_lock) others = [.. _conversations.Since(l.Cli, l.Folder, when, l.ConfigFolder).Where(id => id != l.SessionId).Take(10)];
        return others.Select(id => Last(l.Cli, id, typed, l.ConfigFolder)).FirstOrDefault(a => a is not null);
    }

    /// <summary>
    /// Whether what was typed is in the conversation of a terminal: the proof that the CLI took it. Null for a CLI, or a conversation, whose record cannot be
    /// read. Only the end of it is read: this is asked right after the typing.
    /// </summary>
    internal bool? Took(LiveSession l, string typed)
    {
        if (l.Cli is not ("claude" or "qwen" or "grok" or "codex") || l.SessionId is not { } session || !Conversations.IsId(session)) return null;
        try
        {
            if (FileOf(l.Cli, session, l.ConfigFolder) is not { } file) return null;
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            s.Position = Math.Max(0, s.Length - (8 << 20));
            using var r = new StreamReader(s, Encoding.UTF8);
            while (r.ReadLine() is { } line)
            {
                if (line.Length < 2 || line[0] != '{' || !line.Contains(typed)) continue;
                try { using var j = JsonDocument.Parse(line); if (Heard(l.Cli, j.RootElement).Contains(typed) || Said(l.Cli, j.RootElement).Any(x => x.User && x.Text.Contains(typed))) return true; }
                catch (JsonException) { /* cut in the middle */ }
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    public string? Last(string cli, string? session, string? after, string? configFolder = null)
    {
        if (session is null || !Conversations.IsId(session)) return null;
        try
        {
            if (cli == "opencode") return OpenCode(session, after);
            return FileOf(cli, session, configFolder) is { } file ? InFile(cli, file, after) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>What opencode has running in a conversation: what waits for a permission is there before it asks.</summary>
    internal List<PendingCall> Running(string session)
    {
        var all = new List<PendingCall>();
        if (!session.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || !File.Exists(OpenCodeFile)) return all;
        foreach (var row in Sqlite.Read(OpenCodeFile, $"select data from session_part where session_id = '{session}' and type = 'tool' order by time_created desc limit 40") ?? [])
            try
            {
                using var j = JsonDocument.Parse(row[0]);
                if (j.RootElement.TryGetProperty("state", out var state) && Str(state, "status") == "running" && state.TryGetProperty("input", out var input) && Str(j.RootElement, "id") is { } id)
                    all.Add(new(Str(j.RootElement, "name") ?? "", input.Clone(), id));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return all;
    }

    /// <summary>Where this conversation is. More than one when it is in two projects, or when a folder is a link to another.</summary>
    internal IEnumerable<string> ClaudeFiles(string session, string? configFolder)
    {
        var roots = home is not null ? [Path.Combine(_home, ".claude", "projects")] : Recent.Roots;
        return (configFolder is { Length: > 0 } ? roots.Prepend(Path.Combine(configFolder, "projects")) : roots).Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories).Select(d => Path.Combine(d, session + ".jsonl")).Where(File.Exists);
    }

    internal string? FileOf(string cli, string session, string? configFolder)
    {
        // One folder for each project, and in it the conversation.
        string? In(string root, params string[] rest) => Directory.Exists(root) ? Directory.EnumerateDirectories(root).Select(d => Path.Combine([d, .. rest])).FirstOrDefault(File.Exists) : null;
        switch (cli)
        {
            case "claude":
                return ClaudeFiles(session, configFolder).FirstOrDefault();
            case "qwen": return In(Path.Combine(_home, ".qwen", "projects"), "chats", session + ".jsonl");
            case "grok":
                return In(Path.Combine(_home, ".grok", "agent-host", "projects"), "agent-transcripts", session, session + ".jsonl") ?? In(Path.Combine(_home, ".grok", "projects"), "agent-transcripts", session, session + ".jsonl");
            case "codex":
                return Conversations.Newest(configFolder is { Length: > 0 } ? configFolder : Path.Combine(_home, ".codex"), "state_*.sqlite") is { } db && Sqlite.Read(db, $"select rollout_path from threads where id = '{session}'") is [[{ Length: > 0 } path]] && File.Exists(path) ? path : null;
            default: return null;
        }
    }

    /// <summary>
    /// Nobody waits for what a Claude Code asks: its turn is over. Never in the middle of one, whoever began it, nor while a helper that it started is in the middle
    /// of something, because the question may be of it.
    /// </summary>
    internal static bool Settled(string file, DateTime started)
    {
        if (!TurnOver(file)) return false;
        var helpers = Path.ChangeExtension(file, null);
        return !Directory.Exists(helpers) || new DirectoryInfo(helpers).EnumerateFiles("*.jsonl", SearchOption.AllDirectories).Where(f => f.LastWriteTimeUtc >= started.ToUniversalTime()).All(f => TurnOver(f.FullName, true));
    }

    /// <summary>
    /// The last thing in this record of Claude Code is the end of a turn: the model gave its answer and asked for no tool, or was interrupted. In doubt, or when nothing was said
    /// yet, it is not.
    /// </summary>
    /// <param name="helper">The record is the one of a helper, where every line says that it is of one.</param>
    internal static bool TurnOver(string file, bool helper = false)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        s.Position = Math.Max(0, s.Length - (1 << 20));
        var buffer = new byte[s.Length - s.Position];
        var n = s.ReadAtLeast(buffer, buffer.Length, false);
        foreach (var line in Encoding.UTF8.GetString(buffer, 0, n).Split('\n').Reverse())
        {
            if (line.Trim().Length == 0) continue;
            try
            {
                using var j = JsonDocument.Parse(line);
                var e = j.RootElement;
                bool On(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                if (On("isSidechain") && !helper || On("isMeta")) continue;
                if (Str(e, "type") == "attachment" && Str(e, "attachment", "type") == "queued_command") return false; // read, and not answered yet
                if (Str(e, "type") == "assistant") return Str(e, "message", "stop_reason") is "end_turn" or "stop_sequence";
                if (Str(e, "type") == "user") {
                    // Only what Claude Code itself wrote there: the result of a tool may have the same words.
                    if (!e.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("content", out var c)) return false;
                    var said = c.ValueKind == JsonValueKind.String ? c.GetString() : c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 1 && c[0].ValueKind == JsonValueKind.Object && Str(c[0], "type") == "text" ? Str(c[0], "text") : null;
                    return said?.StartsWith("[Request interrupted by user", StringComparison.Ordinal) == true;
                }
            }
            catch (JsonException) { return false; } // half of a line: it is still being written, or longer than what was read
        }
        return false;
    }

    /// <summary>From the end, and further back only if it has to: a long conversation has hundreds of megabytes.</summary>
    private static string? InFile(string cli, string file, string? after)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        for (long size = 1 << 20; ; size *= 8)
        {
            s.Position = Math.Max(0, s.Length - size);
            var whole = s.Position == 0;
            var buffer = new byte[s.Length - s.Position];
            var n = s.ReadAtLeast(buffer, buffer.Length, false);
            var (found, last) = (after is null, (string?)null);
            foreach (var line in Encoding.UTF8.GetString(buffer, 0, n).Split('\n'))
            {
                if (line.Length < 2 || line[0] != '{') continue;
                try
                {
                    using var j = JsonDocument.Parse(line);
                    foreach (var (user, text) in Said(cli, j.RootElement))
                        if (user) { if (after is not null && text.Contains(after)) (found, last) = (true, null); }
                        else if (found && text.Trim().Length > 0) last = text.Trim();
                }
                catch (JsonException) { /* cut in the middle */ }
            }
            if (found && last is not null || whole || size > 100 << 20) return last;
        }
    }

    internal static string? Str(JsonElement e, params string[] path)
    {
        foreach (var p in path) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    /// <summary>What one line of the record says, and whether it was the person who said it. What a tool answered is neither.</summary>
    internal static IEnumerable<(bool User, string Text)> Said(string cli, JsonElement e)
    {
        if (e.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return [];
        var m = cli == "codex" ? Str(e, "type") == "response_item" && Str(e, "payload", "type") == "message" ? e.GetProperty("payload") : default
            : e.TryGetProperty("message", out var inside) ? inside : default;
        if (m.ValueKind != JsonValueKind.Object) return [];
        var role = cli is "claude" or "qwen" ? Str(e, "type") : Str(cli == "grok" ? e : m, "role");
        if (role is not ("user" or "assistant")) return [];
        if (!m.TryGetProperty(cli == "qwen" ? "parts" : "content", out var c)) return [];
        if (c.ValueKind == JsonValueKind.String) return [(role == "user", c.GetString()!)];
        if (c.ValueKind != JsonValueKind.Array) return [];
        var text = string.Join("\n", c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && (cli == "qwen" ? !Thought(x) : Str(x, "type") is "text" or "input_text" or "output_text")).Select(x => Str(x, "text")).OfType<string>());
        return text.Length > 0 ? [(role == "user", text)] : [];
    }

    /// <summary>What Claude Code read in the middle of a turn: it is written when the model gets it, and not as something that the person said.</summary>
    private static string Heard(string cli, JsonElement e) => cli == "claude" && Str(e, "attachment", "type") == "queued_command" ? Str(e, "attachment", "prompt") ?? "" : "";

    private static bool Thought(JsonElement part) => part.TryGetProperty("thought", out var t) && t.ValueKind == JsonValueKind.True;

    internal string OpenCodeFile => Path.Combine(home is null && Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(_home, ".local", "share"), "opencode", "opencode.db");

    /// <summary>The conversations that one of Codex started, to help it.</summary>
    internal IEnumerable<string> StartedByCodex(string session, string? configFolder) =>
        Conversations.Newest(configFolder is { Length: > 0 } ? configFolder : Path.Combine(_home, ".codex"), "state_*.sqlite") is { } db
            ? (Sqlite.Read(db, $"select child_thread_id from thread_spawn_edges where parent_thread_id = '{session}'") ?? []).Select(r => r[0]).Where(Conversations.IsId) : [];

    private string? OpenCode(string session, string? after)
    {
        var file = OpenCodeFile;
        if (!File.Exists(file) || Sqlite.Read(file, $"select id, type, data from session_message where session_id = '{session}' and type in ('user', 'assistant') order by seq desc limit 400") is not { } rows) return null;
        string? last = null;
        foreach (var r in rows) // the newest first
        {
            if (r[1] == "user")
            {
                using var j = JsonDocument.Parse(r[2]);
                if (after is not null && Str(j.RootElement, "text")?.Contains(after) == true) return last;
            }
            else if (last is null)
            {
                var parts = Sqlite.Read(file, $"select data from session_part where message_id = '{r[0].Replace("'", "")}' and type = 'text' order by ordinal") ?? [];
                var text = string.Join("\n", parts.Select(p => { using var j = JsonDocument.Parse(p[0]); return Str(j.RootElement, "text"); }).OfType<string>()).Trim();
                if (text.Length > 0) last = text;
                if (last is not null && after is null) return last;
            }
        }
        return null;
    }
}
