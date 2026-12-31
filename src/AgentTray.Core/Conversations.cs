using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>A conversation as its CLI recorded it.</summary>
public sealed record Conversation(string Id, DateTime Created, DateTime Updated)
{
    /// <summary>Its title and how it began, when the CLI records them.</summary>
    public string[] Names { get; init; } = [];
}

/// <summary>
/// Finds which conversation is in each terminal, to resume that one and not just the last of the folder. Grok and Qwen Code record it by
/// process; Codex, opencode and Antigravity keep a database with the folder and the times. Everything is only read, and what cannot be read
/// counts as unknown.
/// </summary>
public sealed partial class Conversations(string? home = null)
{
    private readonly string _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly Dictionary<string, (long Stamp, List<Conversation> Found)> _cache = [];

    public void Fill(List<LiveSession> live, Dictionary<int, ProcInfo> all)
    {
        foreach (var cli in live.Where(s => s.Cli != "claude" && s.Remote is null).GroupBy(s => s.Cli))
        {
            var byProcess = cli.Key is "grok" or "qwen" ? ByProcess(cli.Key) : [];
            foreach (var (pid, id) in byProcess)
                if (cli.FirstOrDefault(s => s.Pid == pid || Desktop.Ancestors(pid, all).Contains(s.Pid)) is { } s) s.SessionId = id;
            if (cli.Key is "grok" or "qwen") { foreach (var s in cli) s.SessionId ??= IdIn(s.Args); continue; }
            foreach (var folder in cli.GroupBy(s => Plain(s.Folder))) Assign([.. folder], Recorded(cli.Key, folder.Key));
        }
    }

    /// <summary>
    /// The conversations that changed while the terminals were open belong to them. With several terminals in one folder, a terminal gets
    /// one created after it opened; two of them could be swapped, but every conversation still comes back.
    /// </summary>
    internal static void Assign(List<LiveSession> terminals, List<Conversation> recorded)
    {
        var free = recorded.OrderByDescending(c => c.Updated).ToList();
        var pending = terminals.OrderByDescending(s => s.Started).ToList();
        if (terminals.Count > 1) // what was already found stays, so that they do not swap at every message
            pending.RemoveAll(s => s.SessionId is { } known && free.RemoveAll(c => c.Id == known) > 0);
        foreach (var s in pending)
        {
            var start = s.Started.ToUniversalTime().AddSeconds(-2);
            var asked = IdIn(s.Args);
            var c = terminals.Count == 1 ? free.FirstOrDefault(x => x.Updated >= start)
                : asked is not null ? free.FirstOrDefault(x => x.Id == asked)
                : free.FirstOrDefault(x => x.Created >= start);
            if (c is not null) free.Remove(c);
            s.SessionId = c?.Id ?? asked ?? s.SessionId;
        }
    }

    /// <summary>
    /// With several terminals of a CLI in one folder, <see cref="Assign"/> only guesses. What is on the screen of each one tells: the last words of its
    /// conversation, or its title. Two that were swapped change places. <paramref name="last"/> gives the last answer of a conversation.
    /// </summary>
    internal void Settle(List<LiveSession> live, Func<string, string, string?> last)
    {
        foreach (var group in live.Where(s => s.Cli is "codex" or "opencode" or "agy" && s.Remote is null).GroupBy(s => (s.Cli, Folder: Plain(s.Folder))).Where(g => g.Count() > 1))
        {
            var since = group.Min(s => s.Started).ToUniversalTime().AddSeconds(-2);
            var mine = group.Select(s => s.SessionId).ToHashSet();
            var talks = Recorded(group.Key.Cli, group.Key.Folder).Where(c => c.Updated >= since || mine.Contains(c.Id)).ToList();
            Match([.. group], talks.ToDictionary(c => c.Id, c =>
            {
                if (!_words.TryGetValue(c.Id, out var w) || w.Updated != c.Updated) _words[c.Id] = w = (c.Updated, [.. c.Names, last(group.Key.Cli, c.Id) ?? ""]);
                return w.Words;
            }));
        }
    }

    private readonly Dictionary<string, (DateTime Updated, string[] Words)> _words = [];

    internal static void Match(List<LiveSession> terminals, Dictionary<string, string[]> words)
    {
        var pairs = terminals.SelectMany(s => { var screen = Bare(s.Seen); return words.Select(w => (Terminal: s, Id: w.Key, Score: w.Value.Sum(x => Shown(screen, x)))); }).Where(p => p.Score > 0).ToList();
        while (pairs.Count > 0)
        {
            var best = pairs.MaxBy(p => p.Score);
            var rivals = pairs.Where(p => p != best && (p.Terminal == best.Terminal || p.Id == best.Id)).ToList();
            pairs.RemoveAll(p => p.Terminal == best.Terminal || p.Id == best.Id);
            if (rivals.Any(p => p.Score == best.Score) || best.Terminal.SessionId == best.Id) continue; // it does not tell one from the other, or it is already right
            foreach (var other in terminals.Where(s => s.SessionId == best.Id)) other.SessionId = best.Terminal.SessionId;
            best.Terminal.SessionId = best.Id;
        }
    }

    /// <summary>How much of a text is on a screen: its beginning or its end, whatever the screen did to its lines.</summary>
    private static int Shown(string screen, string text)
    {
        var t = Bare(text);
        if (t.Length < 4) return 0;
        var size = Math.Min(t.Length, 60);
        return screen.Contains(t[..size]) || screen.Contains(t[^size..]) ? size : 0;
    }

    private static string Bare(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>The conversation the command line asks for. A fork starts another one.</summary>
    internal static string? IdIn(List<string> args)
    {
        if (args.Contains("fork") || args.Contains("--fork") || args.Contains("--fork-session")) return null;
        for (var i = 0; i < args.Count; i++)
        {
            var (name, value) = args[i].Split('=', 2) is [var n, var v] ? (n, v) : (args[i], i + 1 < args.Count ? args[i + 1] : "");
            if (name is "resume" or "--resume" or "-r" or "--session" or "-s" or "--session-id" or "--conversation" && Id().IsMatch(value)) return value;
        }
        return null;
    }

    [GeneratedRegex(@"^([0-9a-fA-F]{8}-[0-9a-fA-F-]{27}|ses_\w{10,})$")] private static partial Regex Id();

    internal static bool IsId(string id) => Id().IsMatch(id);

    /// <summary>The conversations of a folder that changed since a moment, the last one first.</summary>
    internal IEnumerable<string> Since(string cli, string folder, DateTime when) => Recorded(cli, Plain(folder)).Where(c => c.Updated >= when.AddSeconds(-2)).OrderByDescending(c => c.Updated).Select(c => c.Id);

    private List<(int Pid, string Id)> ByProcess(string cli)
    {
        var r = new List<(int, string)>();
        void Add(JsonElement e, string id) { if (e.TryGetProperty("pid", out var p) && p.TryGetInt32(out var pid) && e.TryGetProperty(id, out var s) && s.GetString() is { } found && Id().IsMatch(found)) r.Add((pid, found)); }
        try
        {
            if (cli == "grok")
            {
                var file = Path.Combine(_home, ".grok", "active_sessions.json");
                if (!File.Exists(file)) return r;
                using var j = JsonDocument.Parse(Store.ReadShared(file));
                foreach (var e in j.RootElement.EnumerateArray()) Add(e, "session_id");
            }
            else if (Directory.Exists(Path.Combine(_home, ".qwen", "sessions")))
                foreach (var f in Directory.EnumerateFiles(Path.Combine(_home, ".qwen", "sessions"), "*.json"))
                {
                    using var j = JsonDocument.Parse(Store.ReadShared(f));
                    Add(j.RootElement, "sessionId");
                }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { /* being written: next round */ }
        return r;
    }

    /// <summary>The same folder is written in several ways: with \\?\, with one bar or the other, as a file address.</summary>
    internal static string Plain(string folder)
    {
        if (folder.StartsWith("file://")) folder = Uri.UnescapeDataString(folder[7..]);
        folder = folder.Replace('\\', '/');
        if (folder.StartsWith("//?/")) folder = folder[4..];
        if (folder.Length > 2 && folder[0] == '/' && folder[2] == ':') folder = folder[1..];
        return folder.TrimEnd('/').ToLowerInvariant();
    }

    private List<Conversation> Recorded(string cli, string folder)
    {
        var (file, queries) = cli switch
        {
            "codex" => (Newest(Path.Combine(_home, ".codex"), "state_*.sqlite"), new[]
            {
                "select id, cwd, created_at, updated_at, title, name from threads where source <> 'exec' and source not like '{%' order by updated_at desc limit 200",
                "select id, cwd, created_at, updated_at from threads where source <> 'exec' and source not like '{%' order by updated_at desc limit 200",
            }),
            "opencode" => (Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(_home, ".local", "share"), "opencode", "opencode.db"), new[]
            {
                "select id, directory, time_created, time_updated, title from session_v2 where parent_id is null order by time_updated desc limit 200",
                "select id, directory, time_created, time_updated, title from session where parent_id is null order by time_updated desc limit 200",
                "select id, directory, time_created, time_updated from session_v2 where parent_id is null order by time_updated desc limit 200",
                "select id, directory, time_created, time_updated from session where parent_id is null order by time_updated desc limit 200",
            }),
            "agy" => (Path.Combine(_home, ".gemini", "antigravity-cli", "conversation_summaries.db"), new[] { "select conversation_id, workspace_uris, last_modified_time, last_modified_time, title from conversation_summaries where nesting_depth = 0 order by last_modified_time desc limit 200", "select conversation_id, workspace_uris, last_modified_time, last_modified_time from conversation_summaries where nesting_depth = 0 order by last_modified_time desc limit 200" }),
            _ => (null, []),
        };
        if (file is null || !File.Exists(file)) return [];
        var wal = new FileInfo(file + "-wal");
        var stamp = File.GetLastWriteTimeUtc(file).Ticks ^ (wal.Exists ? wal.LastWriteTimeUtc.Ticks * 31 + wal.Length : 0);
        var key = cli + folder;
        if (_cache.TryGetValue(key, out var known) && known.Stamp == stamp) return known.Found;
        var rows = queries.Select(q => Sqlite.Read(file, q)).FirstOrDefault(r => r is { Count: > 0 });
        if (rows is null) return known.Found ?? [];
        var found = rows.Where(r => Id().IsMatch(r[0]) && Folders(r[1]).Any(f => Plain(f) == folder)).Select(r => new Conversation(r[0], Time(r[2]), Time(r[3])) { Names = r[4..] }).ToList();
        _cache[key] = (stamp, found);
        return found;
    }

    private static string[] Folders(string s)
    {
        try { return s.StartsWith('[') ? JsonSerializer.Deserialize(s, WireJson.Default.StringArray) ?? [] : [s]; }
        catch (JsonException) { return []; }
    }

    private static DateTime Time(string s) => long.TryParse(s, out var n) ? DateTimeOffset.FromUnixTimeMilliseconds(n < 100_000_000_000 ? n * 1000 + 999 : n).UtcDateTime
        : DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : default;

    internal static string? Newest(string folder, string pattern) => Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles(pattern).MaxBy(f => f.LastWriteTimeUtc)?.FullName : null;
}

/// <summary>Reads another program's database with the SQLite that comes with the system.</summary>
internal static partial class Sqlite
{
    static Sqlite() => NativeLibrary.SetDllImportResolver(typeof(Sqlite).Assembly, (name, _, _) =>
        name == "sqlite" && NativeLibrary.TryLoad(OperatingSystem.IsWindows() ? "winsqlite3" : OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0", out var h) ? h : 0);

    [LibraryImport("sqlite", StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_open_v2(string file, out nint db, int flags, nint vfs);
    [LibraryImport("sqlite")] private static partial int sqlite3_close_v2(nint db);
    [LibraryImport("sqlite")] private static partial int sqlite3_busy_timeout(nint db, int ms);
    [LibraryImport("sqlite", StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_prepare_v2(nint db, string sql, int length, out nint statement, nint tail);
    [LibraryImport("sqlite")] private static partial int sqlite3_step(nint statement);
    [LibraryImport("sqlite")] private static partial int sqlite3_finalize(nint statement);
    [LibraryImport("sqlite")] private static partial int sqlite3_column_count(nint statement);
    [LibraryImport("sqlite")] private static partial nint sqlite3_column_text(nint statement, int column);

    /// <summary>The rows as text, or null if it cannot be read now.</summary>
    public static List<string[]>? Read(string file, string sql)
    {
        nint db = 0, statement = 0;
        try
        {
            if (sqlite3_open_v2(file, out db, 1, 0) != 0) return null; // read only
            _ = sqlite3_busy_timeout(db, 200);
            if (sqlite3_prepare_v2(db, sql, -1, out statement, 0) != 0) return null;
            var r = new List<string[]>();
            int step;
            while ((step = sqlite3_step(statement)) == 100)
                r.Add([.. Enumerable.Range(0, sqlite3_column_count(statement)).Select(i => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i)) ?? "")]);
            return step == 101 ? r : null;
        }
        catch (DllNotFoundException) { return null; }
        finally { if (statement != 0) _ = sqlite3_finalize(statement); if (db != 0) _ = sqlite3_close_v2(db); }
    }
}
