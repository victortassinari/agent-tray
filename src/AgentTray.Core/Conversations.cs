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
/// Finds which conversation is in each terminal, to resume that one and not just the last of the folder. Grok and Qwen Code keep a file that says it by
/// process; Codex and Antigravity write it in their logs. For opencode, and for these when the log does not tell, there is a database with the folder and
/// the times, and then the screen. Everything is only read, and what cannot be read counts as unknown.
/// </summary>
public sealed partial class Conversations(string? home = null)
{
    private readonly string _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly Dictionary<string, (long Stamp, List<Conversation> Found)> _cache = [];

    /// <summary>Where Codex keeps the conversations of a terminal: each account has its own. Null in the others, that have one place.</summary>
    private string? HomeOf(LiveSession s) => s.Cli != "codex" ? null : s.ConfigFolder is { Length: > 0 } own ? Path.TrimEndingDirectorySeparator(own) : Path.Combine(_home, ".codex");

    public void Fill(List<LiveSession> live, Dictionary<int, ProcInfo> all)
    {
        foreach (var cli in live.Where(s => s.Cli != "claude" && s.Remote is null).GroupBy(s => s.Cli))
        {
            var byProcess = cli.Key is "grok" or "qwen" ? ByProcess(cli.Key) : [];
            // The number of a process that ended is given to another one: what was written before the terminal opened is not about it.
            foreach (var (pid, id, at) in byProcess)
                if (cli.FirstOrDefault(s => s.Pid == pid || Desktop.Ancestors(pid, all).Contains(s.Pid)) is { } s && at >= s.Started.ToUniversalTime().AddSeconds(-5)) s.SessionId = id;
            if (cli.Key is "grok" or "qwen")
            {
                foreach (var s in cli)
                {
                    s.SessionId ??= IdIn(s.Args);
                    // Qwen Code gives a number to a conversation before anything is said, and refuses to come back to one like that.
                    s.Sure = s.Blank = cli.Key == "qwen" && s.SessionId is { } id && Unsaid(id);
                    if (s.Blank) s.SessionId = null;
                }
                continue;
            }
            foreach (var folder in cli.GroupBy(s => (Path: Plain(s.Folder), Home: HomeOf(s))))
            {
                var recorded = Recorded(cli.Key, folder.Key.Path, out var readable, folder.Key.Home);
                foreach (var s in folder)
                {
                    var (id, silent) = Logged(s, all, recorded);
                    // Alone in the folder, what changed there is still its own, whatever the log says.
                    if (id is not null || silent && folder.Count() > 1 && IdIn(s.Args) is null) (s.SessionId, s.Sure) = (id, true);
                    else if (s.Cli == "agy") s.Sure = false;
                }
                // A guess from before the log told is wrong if that one is of another terminal.
                foreach (var s in folder) if (!s.Sure && folder.Any(o => o.Sure && o.SessionId == s.SessionId)) s.SessionId = null;
                Assign([.. folder.Where(s => !s.Sure)], [.. recorded.Where(c => !folder.Any(s => s.Sure && s.SessionId == c.Id))]);
                foreach (var s in folder) s.Blank = readable && s.SessionId is null;
            }
        }
    }

    private bool Unsaid(string id)
    {
        var projects = Path.Combine(_home, ".qwen", "projects");
        if (!Directory.Exists(projects)) return false;
        var chats = Directory.EnumerateDirectories(projects).Select(d => Path.Combine(d, "chats", id)).ToList();
        return chats.Any(c => File.Exists(c + ".runtime.json")) && !chats.Any(c => File.Exists(c + ".jsonl"));
    }

    private readonly Dictionary<int, (DateTime Started, DateTime Next, string? Id, string? File, long Size, bool Silent)> _logged = [];

    /// <summary>The conversation that the CLI itself wrote, in its log, that this process is in. The last one, as the person may go to another.</summary>
    /// <returns>And whether it has a log that tells of no conversation. Two of Antigravity that opened in the same second share one log: one of them is left without.</returns>
    private (string? Id, bool Silent) Logged(LiveSession s, Dictionary<int, ProcInfo> all, List<Conversation> recorded)
    {
        if (s.Cli is not ("codex" or "agy")) return default;
        if (!_logged.TryGetValue(s.Pid, out var k) || k.Started != s.Started) k = (s.Started, default, null, null, 0, false);
        if (DateTime.UtcNow < k.Next) return (k.Id, k.Silent);
        k.Next = DateTime.UtcNow.AddSeconds(k.Id is null ? 4 : 15);
        try
        {
            var pids = all.Keys.Where(p => Desktop.Ancestors(p, all).Contains(s.Pid)).Prepend(s.Pid).ToList();
            var since = s.Started.ToUniversalTime().AddSeconds(-5);
            // A helper of the conversation has one of its own, that is not in the list.
            if (s.Cli == "codex" && Newest(HomeOf(s)!, "logs_*.sqlite") is { } db)
            {
                var from = new DateTimeOffset(since).ToUnixTimeSeconds();
                var who = string.Join(" or ", pids.Select(p => $"process_uuid >= 'pid:{p}:' and process_uuid < 'pid:{p};'"));
                k.Id = Sqlite.Read(db, $"select thread_id from logs where thread_id is not null and ts >= {from} and ({who}) group by thread_id order by max(id) desc limit 50")?.Select(r => r[0]).FirstOrDefault(id => recorded.Any(c => c.Id == id)) ?? k.Id;
            }
            else if (s.Cli == "agy")
            {
                k.File ??= Directory.Exists(Path.Combine(_home, ".gemini", "antigravity-cli", "log")) ? new DirectoryInfo(Path.Combine(_home, ".gemini", "antigravity-cli", "log")).EnumerateFiles("*.log")
                    .Where(f => f.LastWriteTimeUtc >= since).Select(f => f.FullName).FirstOrDefault(f => Head(f) is var head && Regex.Count(head, @"process with pid \d") == 1 && pids.Any(p => Regex.IsMatch(head, $@"process with pid {p}\b"))) : null;
                if (k.File is not null && new FileInfo(k.File).Length is var size && size != k.Size)
                {
                    k.Size = size;
                    var told = Moved().Matches(Store.ReadShared(k.File)).Select(m => m.Groups[1].Value).ToList();
                    k.Id = told.LastOrDefault(id => recorded.Any(c => c.Id == id)) ?? k.Id;
                    k.Silent = told.Count == 0;
                    if (k.Id is null) k.Size = 0; // the list may learn it later than the log
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
        _logged[s.Pid] = k;
        return (k.Id, k.Silent);
    }

    private static string Head(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[4096];
        return System.Text.Encoding.UTF8.GetString(b, 0, f.ReadAtLeast(b, b.Length, false));
    }

    [GeneratedRegex(@"\b(?:Created|Resuming) conversation ([0-9a-f-]{36})")] private static partial Regex Moved();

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
                : s.Said.Last ? null
                : free.FirstOrDefault(x => x.Created >= start);
            // Asked for the last one, and nothing was said there since: it is the last from before.
            if (c is null && asked is null && s.SessionId is null && s.Said.Last) c = free.FirstOrDefault(x => x.Updated < start);
            if (c is not null) free.Remove(c);
            s.SessionId = c?.Id ?? asked ?? s.SessionId;
        }
    }

    /// <summary>
    /// With several terminals of a CLI in one folder, <see cref="Assign"/> only guesses. What is on the screen of each one tells: the last words of its
    /// conversation, or its title. Two that were swapped change places. <paramref name="last"/> gives the last answer of a conversation, by its CLI, its id and <see cref="HomeOf"/>.
    /// </summary>
    internal void Settle(List<LiveSession> live, Func<string, string, string?, string?> last)
    {
        foreach (var s in live.Where(s => s.Cli == "opencode" && s.Remote is null && s.Seen.Length > 0))
        {
            // One that is going back to a conversation starts there too.
            s.Sure = AtHome(s.Seen) && (IdIn(s.Args) is null || DateTime.Now - s.Started > TimeSpan.FromMinutes(1));
            if (s.Sure) (s.SessionId, s.Blank) = (null, true);
        }
        foreach (var group in live.Where(s => s.Cli is "codex" or "opencode" or "agy" && s.Remote is null).GroupBy(s => (s.Cli, Folder: Plain(s.Folder), Home: HomeOf(s))).Where(g => g.Any(s => !s.Sure) && (g.Count() > 1 || g.Any(s => s.SessionId is null))))
        {
            var since = group.Min(s => s.Started).ToUniversalTime().AddSeconds(-2);
            var mine = group.Select(s => s.SessionId).ToHashSet();
            var sure = group.Where(s => s.Sure).Select(s => s.SessionId).ToHashSet();
            // One that was picked from the list of the CLI, and where nothing was said yet, is an old one.
            var talks = Recorded(group.Key.Cli, group.Key.Folder, out _, group.Key.Home).OrderByDescending(c => c.Updated).Where((c, i) => c.Updated >= since || mine.Contains(c.Id) || i < 20 && mine.Contains(null)).Where(c => !sure.Contains(c.Id)).ToList();
            Match([.. group.Where(s => !s.Sure)], talks.ToDictionary(c => c.Id, c =>
            {
                if (!_words.TryGetValue(c.Id, out var w) || w.Updated != c.Updated) _words[c.Id] = w = (c.Updated, [.. c.Names, last(group.Key.Cli, c.Id, group.Key.Home) ?? "", group.Key.Cli == "opencode" ? Asked(c.Id) : ""]);
                return w.Words;
            }), [.. talks.Where(c => c.Updated >= since).Select(c => c.Id)]);
        }
    }

    private readonly Dictionary<string, (DateTime Updated, string[] Words)> _words = [];

    /// <summary>opencode is at its first screen, with no conversation.</summary>
    internal static bool AtHome(string screen) => Home().IsMatch(screen);

    [GeneratedRegex(@"^\s*┃\s+Ask anything…|█▀▀█ █▀▀█ █▀▀█ █▀▀▄", RegexOptions.Multiline)] private static partial Regex Home();

    /// <summary>The first line of opencode has the titles of the last conversations, that are not the one on the screen.</summary>
    private static string Content(LiveSession s) => s.Cli == "opencode" && s.Seen.TrimStart() is var seen && seen.Split('\n', 2) is [var first, var rest] && first.Contains("• ") ? rest : s.Seen;

    /// <summary>The last thing the person said in a conversation of opencode.</summary>
    private string Asked(string id) => IsId(id) && File.Exists(OpenCodeData)
        ? Sqlite.Read(OpenCodeData, $"select json_extract(data, '$.text') from session_message where session_id = '{id}' and type = 'user' order by seq desc limit 1") is [[var said], ..] ? said : "" : "";

    private string OpenCodeData => Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(_home, ".local", "share"), "opencode", "opencode.db");

    /// <param name="recent">The ones that changed since the terminals opened: they win over an old one with the same words.</param>
    internal static void Match(List<LiveSession> terminals, Dictionary<string, string[]> words, HashSet<string>? recent = null)
    {
        var pairs = terminals.SelectMany(s => { var screen = Bare(Content(s)); return words.Select(w => (Terminal: s, Id: w.Key, Score: w.Value.Sum(x => Shown(screen, x)) is > 0 and var n ? 2 * n + (recent?.Contains(w.Key) == true ? 1 : 0) : 0)); }).Where(p => p.Score > 0).ToList();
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
    internal IEnumerable<string> Since(string cli, string folder, DateTime when, string? home = null) => Recorded(cli, Plain(folder), out _, home).Where(c => c.Updated >= when.AddSeconds(-2)).OrderByDescending(c => c.Updated).Select(c => c.Id);

    private List<(int Pid, string Id, DateTime At)> ByProcess(string cli)
    {
        var r = new List<(int, string, DateTime)>();
        void Add(JsonElement e, string id) { if (e.TryGetProperty("pid", out var p) && p.TryGetInt32(out var pid) && e.TryGetProperty(id, out var s) && s.GetString() is { } found && Id().IsMatch(found)) r.Add((pid, found, e.TryGetProperty("opened_at", out var at) || e.TryGetProperty("startedAt", out at) ? Time(at.ToString()) : DateTime.MaxValue)); }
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

    /// <param name="readable">False when it is not known whether there is one.</param>
    private List<Conversation> Recorded(string cli, string folder, out bool readable, string? home)
    {
        readable = false;
        var (file, queries) = cli switch
        {
            "codex" => (Newest(home is { Length: > 0 } ? home : Path.Combine(_home, ".codex"), "state_*.sqlite"), new[]
            {
                "select id, cwd, created_at, updated_at, title, name from threads where source <> 'exec' and source not like '{%' order by updated_at desc limit 200",
                "select id, cwd, created_at, updated_at from threads where source <> 'exec' and source not like '{%' order by updated_at desc limit 200",
            }),
            "opencode" => (OpenCodeData, new[]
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
        var key = cli + file + folder;
        if (_cache.TryGetValue(key, out var known) && known.Stamp == stamp) { readable = true; return known.Found; }
        var rows = queries.Select(q => Sqlite.Read(file, q)).FirstOrDefault(r => r is { Count: > 0 });
        if (rows is null) return known.Found ?? [];
        readable = true;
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
