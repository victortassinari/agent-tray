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
    /// <summary>Where this Claude Code keeps its things, when it is not the usual folder.</summary>
    public string? ConfigFolder { get; init; }
    public string? Account { get; init; }
    /// <summary>Set when it runs on another computer: what is here is only the ssh.</summary>
    public SavedSession? Remote { get; init; }
    public string Status { get; set; } = "idle";
    /// <summary>When it got to this status, as the CLI writes it. 0 when it did not say.</summary>
    public long StatusAt { get; set; }
    /// <summary>When Claude Code says that it began, which is after the questions that it asks before anything. In milliseconds, or 0.</summary>
    public long ReadyAt { get; set; }
    /// <summary>It did not say when, and that is when its screen was seen to wait.</summary>
    public bool Guessed { get; set; }
    /// <summary>The CLI itself said its status, so it is safe to type when it is idle.</summary>
    public bool Ready { get; set; }
    /// <summary>Its turn is over, and something it started goes on: a command, a monitor.</summary>
    public bool Background { get; set; }
    /// <summary>The CLI itself wrote which conversation is in this process: it is not a guess.</summary>
    public bool Sure { get; set; }
    /// <summary>Nothing was said in it yet, so there is no conversation to come back to.</summary>
    public bool Blank { get; set; }
    /// <summary>What was on its screen the last time it was looked at. Not for Claude Code, that writes down what is needed.</summary>
    public string Seen { get; set; } = "";
    /// <summary>It shows something that is not known, and that did not change for a while.</summary>
    public bool Still { get; set; }
    private CommandFlags? _said;
    /// <summary>What its command line says.</summary>
    internal CommandFlags Said => _said ??= Flags.Of(Cli, Args);
}

/// <summary>Finds, opens, shows and hides the terminals where the CLIs run.</summary>
public sealed class Terminals(Store store)
{
    private readonly Dictionary<int, (DateTime Started, LiveSession? Session)> _known = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> _windows = []; // the watch, the requests and what waits all look for windows, at the same time
    private readonly Conversations _conversations = new();
    private readonly string _claude = Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "sessions");

    /// <summary>Every CLI session with a person in front of it. Details of a process are read once; later rounds cost one snapshot.</summary>
    public List<LiveSession> Scan() { lock (_known) return Looked(); }

    /// <summary>One at a time: the watch, a request and the return after a restart all ask, and what was learned is shared.</summary>
    private List<LiveSession> Looked()
    {
        var all = Desktop.Current.Processes();
        foreach (var gone in _known.Keys.Where(p => !all.ContainsKey(p)).ToList()) _known.Remove(gone);
        var r = new List<LiveSession>();
        foreach (var p in all.Values)
        {
            if (Candidate(p.Exe) is not { } hint) continue;
            if (!_known.TryGetValue(p.Pid, out var k))
            {
                if (Desktop.Current.Details(p.Pid) is not { } d) continue; // still starting, or another user's
                k = (d.Started, hint == "ssh" ? IdentifyRemote(d, p.Pid) : Identify(p, hint, d, all));
                _known[p.Pid] = k;
            }
            if (k.Session is not { } s) continue;
            if (s is { Cli: "claude", Remote: null }) ReadClaude(s);
            r.Add(s);
        }
        // A CLI may start a copy of itself: only the outermost process is the session.
        var pids = r.Select(s => s.Pid).ToHashSet();
        r = r.Where(s => !Desktop.Ancestors(s.Pid, all).Any(pids.Contains)).OrderBy(s => s.Started).ToList();
        _conversations.Fill(r, all);
        return r;
    }

    private static string? Candidate(string exe)
    {
        var n = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        return n is "node" or "ssh" ? n : Cli.All.Any(c => c.Program == n) ? n : null;
    }

    /// <summary>Only the ssh opened here: the others are not ours to touch.</summary>
    private LiveSession? IdentifyRemote(ProcDetails d, int pid) => d.Args.Contains("-F") && Remote.Of(store, d.TrayId) is { } s
        ? new() { Pid = pid, Cli = s.Cli, Folder = s.Folder, Args = [], TrayId = d.TrayId, Started = d.Started, SessionId = s.SessionId, Name = s.Name, Account = s.Account, Remote = s } : null;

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
        if (Desktop.Ancestors(p.Pid, all).Contains(Environment.ProcessId)) return null;
        var parents = cli.Id != "claude" ? [] : Desktop.Ancestors(p.Pid, all).Take(6).Where(all.ContainsKey).Select(Desktop.Current.Details).OfType<ProcDetails>().Select(x => x.Args);
        return new() { Pid = p.Pid, Cli = cli.Id, Folder = Flags.Of(cli.Id, args).Folder is { } own ? Path.GetFullPath(own, d.Folder) : d.Folder, Args = args, SessionId = cli.Id == "claude" ? Conversations.IdIn(args) : null, TrayId = d.TrayId, Started = d.Started, ConfigFolder = cli.Id == "codex" ? d.CodexHome : d.ConfigFolder,
            Account = cli.Id switch { "claude" => Accounts.Of(d.ConfigFolder, parents), "codex" => CodexAccounts.Of(d.CodexHome), _ => null } };
    }

    /// <summary>Claude Code writes the name, id and status of each session in a small file.</summary>
    internal void ReadClaude(LiveSession s)
    {
        try
        {
            var path = Path.Combine(s.ConfigFolder is { Length: > 0 } own ? Path.Combine(own, "sessions") : _claude, $"{s.Pid}.json");
            // One from before this process is of another that had the same number and did not end well. The slack is for a clock that was set meanwhile.
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < s.Started.ToUniversalTime() - TimeSpan.FromMinutes(1))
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
            s.ReadyAt = j.RootElement.TryGetProperty("startedAt", out var began) && began.ValueKind == JsonValueKind.Number && began.TryGetInt64(out var first) ? first : 0;
            s.StatusAt = j.RootElement.TryGetProperty("statusUpdatedAt", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out var ms) ? ms : 0;
            s.Ready = Get("status") is not null;
            s.Background = Get("status") is not (null or "busy" or "waiting" or "idle"); // "shell", and whatever else it comes to say
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* being written: next round */ }
    }

    /// <summary>
    /// Reads the status from the screen, for a CLI that does not write it. What is not recognized counts as not ready, so nothing is typed there.
    /// </summary>
    public LiveSession WithStatus(LiveSession l)
    {
        if (l.Cli == "claude" || l.Remote is not null) return l;
        var (status, background, _) = OnScreen(l);
        (l.Status, l.Ready, l.Background) = (status ?? (l.Still ? "waiting" : "idle"), status is not null, background);
        if (l.Status != "waiting") l.StatusAt = 0; // the next question is another one
        return l;
    }

    /// <summary>The same, without writing it down. The status is null when the screen is not recognized.</summary>
    internal (string? Status, bool Background, string Text) OnScreen(LiveSession l) => Shown(l, Desktop.Current.Screen(Find(l.TrayId ?? ""), l.Pid));

    /// <summary>The same for all of these, which is done every few seconds: with one helper program, and not one for each.</summary>
    internal List<(LiveSession Session, string? Status, bool Background)> OnScreens(List<LiveSession> all)
    {
        if (all.Count == 0) return [];
        var texts = Desktop.Current.Screens([.. all.Select(l => (Find(l.TrayId ?? ""), l.Pid))]);
        var r = new List<(LiveSession, string?, bool)>();
        foreach (var l in all)
        {
            var (status, background, _) = Shown(l, texts.GetValueOrDefault(l.Pid, ""));
            r.Add((l, status, background));
        }
        return r;
    }

    /// <summary>The program of a plain shell of ours, whose console is the one to read. Null when it was not found. Only Windows needs it.</summary>
    internal int? InShell(string id)
    {
        if (!OperatingSystem.IsWindows()) return (int)Find(id);
        var all = Desktop.Current.Processes();
        foreach (var p in all.Values.Where(p => Path.GetFileNameWithoutExtension(p.Exe).ToLowerInvariant() is "pwsh" or "powershell" or "cmd" or "bash" or "wsl" or "ssh" or "nu"))
            if (Desktop.Current.Details(p.Pid)?.TrayId == id) return p.Pid;
        return null;
    }

    private static (string? Status, bool Background, string Text) Shown(LiveSession l, string text)
    {
        l.Seen = text;
        return (ScreenState.Read(l.Cli, text), ScreenState.Background(l.Cli, text), text);
    }

    private readonly Answers _answers = new();
    internal void Settle(List<LiveSession> live) { lock (_known) _conversations.Settle(live, (cli, id, home) => _answers.Last(cli, id, null, home)); }

    // ---------------------------------------------------------------- opening

    public static string Mark(string id) => $"[{id}]";

    /// <summary>Opens a terminal window for the session. The mark in the title is how the window is found again, even hidden.</summary>
    public async Task<nint> Open(SavedSession s, IEnumerable<string> cliArgs, bool visible, Dictionary<string, string>? environment = null)
    {
        var remote = s.Host is not null;
        if (!remote && !Directory.Exists(s.Folder)) throw new InvalidOperationException($"The folder does not exist: {s.Folder}");
        var (exe, args) = remote ? Remote.Prepare(store, s, [.. cliArgs])
            : Accounts.Through(s.Cli == "claude" ? s.Account : null, s.Cli, Cli.Get(s.Cli).Find() ?? throw new InvalidOperationException($"{Cli.Get(s.Cli).Label} was not found in PATH."), cliArgs);
        if (!remote && s.Cli == "codex") foreach (var (k, v) in CodexAccounts.Variables(s.Account)) (environment ??= [])[k] = v;
        await Clear(s.Id);
        Desktop.Current.OpenTerminal(store, s.Id, $"{TitleOf(s.Name)} {Mark(s.Id)}", remote ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : s.Folder, exe, args, environment);
        for (var i = 0; i < 300; i++)
        {
            if (Find(s.Id) is { } w and not 0)
            {
                if (!Desktop.Current.OpensHidden) { if (!visible) Conceal(s.Id, w); }
                else if (visible && Desktop.Current.HasScreen) Desktop.Current.Show(w);
                return w;
            }
            await Task.Delay(50);
        }
        store.Log($"window not found for {s.Id}");
        return 0;
    }

    /// <summary>
    /// When a program falls, Windows Terminal keeps its window with the last words, and the same mark in the title.
    /// It goes away first: it would be taken for the new one, and then hiding and closing would act on the wrong window.
    /// </summary>
    private async Task Clear(string id)
    {
        if (!OperatingSystem.IsWindows() || Find(id) == 0 || Scan().Any(l => l.TrayId == id)) return;
        for (var i = 0; i < 60 && Find(id) is var old and not 0; i++)
        {
            if (i % 20 == 0) Desktop.Current.Close(old);
            await Task.Delay(50);
        }
    }

    /// <summary>Windows Terminal may show its new window a moment after it was hidden, more so when several open together.</summary>
    private void Conceal(string id, nint w)
    {
        lock (_concealed) _concealed.Add(id);
        Desktop.Current.Hide(w);
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 300; i++)
            {
                await Task.Delay(100);
                lock (_concealed)
                {
                    if (!_concealed.Contains(id)) return;
                    if (!Desktop.Current.IsWindow(w)) break;
                    if (Desktop.Current.IsWindowVisible(w)) { store.Log($"the window of {id} came up by itself after {i / 10.0} s; hidden again"); Desktop.Current.Hide(w); }
                }
            }
            Reveal(id);
        });
    }

    private readonly HashSet<string> _concealed = [];

    /// <summary>The person asked for it: from here on nothing hides it.</summary>
    internal void Reveal(string id) { lock (_concealed) _concealed.Remove(id); }
    internal void RevealAll() { lock (_concealed) _concealed.Clear(); }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (nint Window, DateTime At)> _hosts = [];

    /// <summary>The window of a session opened elsewhere, or 0. Asking takes a moment, so the answer is kept.</summary>
    public nint HostOf(int pid)
    {
        if (_hosts.TryGetValue(pid, out var known) && (known.Window != 0 ? Desktop.Current.IsWindow(known.Window) : DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1))) return known.Window;
        nint w = 0;
        try { w = Desktop.Current.HostOf(pid); } catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { store.Log($"window of {pid}: {e.Message}"); }
        _hosts[pid] = (w, DateTime.UtcNow);
        return w;
    }

    private static string TitleOf(string name) => new(name.Where(c => c != ';' && c != '"' && c != '\\' && !char.IsControl(c)).Take(60).ToArray());

    /// <summary>Window of a terminal opened here, or 0.</summary>
    public nint Find(string id)
    {
        // On macOS the first one seen may be an empty window that Terminal brought back; there, the list itself is kept for a moment.
        if (!OperatingSystem.IsMacOS() && _windows.TryGetValue(id, out var h) && Desktop.Current.IsWindow(h)) return h;
        _windows.TryRemove(id, out _);
        var w = Desktop.Current.FindTerminal(Mark(id));
        return w == 0 ? 0 : _windows[id] = w;
    }
}
