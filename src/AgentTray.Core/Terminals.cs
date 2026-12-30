using System.Diagnostics;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>A session found running.</summary>
public sealed class LiveSession
{
    public int Pid { get; init; }
    public required string Cli { get; init; }
    public required string Folder { get; init; }
    public required List<string> Args { get; init; }
    public string? TrayId { get; init; }
    public DateTime Started { get; init; }
    public string? SessionId { get; set; }
    public string? Name { get; set; }
    public string Status { get; set; } = "idle";
}

/// <summary>Finds, opens, shows and hides the terminals where the CLIs run.</summary>
public sealed class Terminals(Store store)
{
    private const string TerminalClass = "CASCADIA_HOSTING_WINDOW_CLASS";
    private readonly Dictionary<int, (DateTime Started, LiveSession? Session)> _known = [];
    private readonly Dictionary<string, nint> _windows = [];
    private readonly string _claude = Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "sessions");

    /// <summary>Every CLI session with a person in front of it. Details of a process are read once; later rounds cost one snapshot.</summary>
    public List<LiveSession> Scan()
    {
        var all = Native.Processes();
        foreach (var gone in _known.Keys.Where(p => !all.ContainsKey(p)).ToList()) _known.Remove(gone);
        var r = new List<LiveSession>();
        foreach (var p in all.Values)
        {
            if (Candidate(p.Exe) is not { } hint) continue;
            if (!_known.TryGetValue(p.Pid, out var k))
            {
                if (Native.Details(p.Pid) is not { } d) continue; // still starting, or another user's
                k = (d.Started, Identify(p, hint, d, all));
                _known[p.Pid] = k;
            }
            if (k.Session is not { } s) continue;
            if (s.Cli == "claude") ReadClaude(s);
            r.Add(s);
        }
        // A CLI may start a copy of itself: only the outermost process is the session.
        var pids = r.Select(s => s.Pid).ToHashSet();
        return r.Where(s => !Ancestors(s.Pid, all).Any(pids.Contains)).OrderBy(s => s.Started).ToList();
    }

    private static string? Candidate(string exe)
    {
        var n = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        return n == "node" ? "node" : Cli.All.Any(c => c.Program == n) ? n : null;
    }

    private static LiveSession? Identify(ProcInfo p, string hint, ProcDetails d, Dictionary<int, ProcInfo> all)
    {
        var args = d.Args;
        if (hint == "node")
        {
            // qwen and others run as `node <package>/cli.js`.
            var script = args.Skip(1).FirstOrDefault(a => !a.StartsWith('-'))?.Replace('\\', '/') ?? "";
            hint = Cli.All.FirstOrDefault(c => script.EndsWith($"/{c.Program}.js") || script.Contains($"/{c.Program}-code/") || script.Contains($"/{c.Program}/bin/"))?.Id ?? "";
            if (hint.Length == 0) return null;
            args = args.SkipWhile(a => a.Replace('\\', '/') != script).ToList();
        }
        var cli = Cli.All.First(c => c.Program == hint || c.Id == hint);
        if (!cli.IsTerminal(args)) return null;
        // What an agent of ours runs is shown as the agent, not as a terminal.
        if (Ancestors(p.Pid, all).Contains(Environment.ProcessId)) return null;
        return new() { Pid = p.Pid, Cli = cli.Id, Folder = d.Folder, Args = args, TrayId = d.TrayId, Started = d.Started };
    }

    private static IEnumerable<int> Ancestors(int pid, Dictionary<int, ProcInfo> all)
    {
        var seen = new HashSet<int>();
        while (all.TryGetValue(pid, out var p) && seen.Add(pid) && p.Parent != 0) yield return pid = p.Parent;
    }

    /// <summary>Claude Code writes the name, id and status of each session in a small file.</summary>
    private void ReadClaude(LiveSession s)
    {
        try
        {
            var path = Path.Combine(_claude, $"{s.Pid}.json");
            if (!File.Exists(path))
            {
                // It only writes the file after the first questions (trust this folder?, sign in): in a hidden window nobody would see them.
                s.Status = s.TrayId is not null && DateTime.UtcNow - s.Started.ToUniversalTime() > TimeSpan.FromSeconds(20) ? "waiting" : "idle";
                return;
            }
            using var j = JsonDocument.Parse(Store.ReadShared(path));
            string? Get(string n) => j.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            s.SessionId = Get("sessionId") ?? s.SessionId;
            s.Name = Get("nameSource") == "derived" ? null : Get("name");
            s.Status = Get("status") switch { "busy" => "working", "waiting" => "waiting", _ => "idle" };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* being written: next round */ }
    }

    // ---------------------------------------------------------------- opening

    public static string Mark(string id) => $"[{id}]";

    /// <summary>Opens a Windows Terminal window for the session. The mark in the title is how the window is found again, even hidden.</summary>
    public async Task<nint> Open(SavedSession s, IEnumerable<string> cliArgs, bool visible)
    {
        if (!Directory.Exists(s.Folder)) throw new InvalidOperationException($"The folder does not exist: {s.Folder}");
        var exe = Cli.Get(s.Cli).Find() ?? throw new InvalidOperationException($"{Cli.Get(s.Cli).Label} was not found in PATH.");
        var terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (!File.Exists(terminal)) throw new InvalidOperationException("Windows Terminal is not installed.");
        var start = new ProcessStartInfo(terminal) { UseShellExecute = false };
        foreach (var a in new[] { "-w", "-1", "new-tab", "--title", $"{TitleOf(s.Name)} {Mark(s.Id)}", "--suppressApplicationTitle", "-d", s.Folder, "cmd.exe", "/d", "/c", CommandLine(s.Id, exe, cliArgs) })
            start.ArgumentList.Add(a);
        Process.Start(start)?.Dispose();
        for (var i = 0; i < 300; i++)
        {
            if (Find(s.Id) is { } w and not 0)
            {
                if (!visible) Native.Hide(w);
                return w;
            }
            await Task.Delay(50);
        }
        store.Log($"window not found for {s.Id}");
        return 0;
    }

    /// <summary>The line that cmd runs. It carries no free text: what cmd or Windows Terminal could take as a command is refused.</summary>
    internal static string CommandLine(string id, string exe, IEnumerable<string> args)
    {
        var parts = new List<string> { $"set AGENT_TRAY_ID={id}&&", $"\"{exe}\"" };
        foreach (var a in args.Prepend(exe))
            if (a.AsSpan().IndexOfAny("&|<>^%!\"\r\n;") >= 0) throw new InvalidOperationException("An argument has a character that is not allowed.");
        parts.AddRange(args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        return string.Join(' ', parts);
    }

    private static string TitleOf(string name) => new(name.Where(c => c != ';' && c != '"' && !char.IsControl(c)).Take(60).ToArray());

    /// <summary>Window of a terminal opened here, or 0.</summary>
    public nint Find(string id)
    {
        if (_windows.TryGetValue(id, out var h) && Native.IsWindow(h)) return h;
        _windows.Remove(id);
        var w = Native.Windows(TerminalClass).FirstOrDefault(x => x.Title.EndsWith(Mark(id)));
        if (w is null) return 0;
        return _windows[id] = w.Handle;
    }

    /// <summary>The terminal window that hosts a session opened elsewhere, or 0. Windows does not say in which tab it is.</summary>
    public static nint HostOf(int pid)
    {
        var parents = Ancestors(pid, Native.Processes()).ToHashSet();
        return Native.Windows(TerminalClass).FirstOrDefault(w => parents.Contains(w.Pid))?.Handle ?? 0;
    }
}
