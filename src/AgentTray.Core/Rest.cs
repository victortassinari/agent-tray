namespace AgentTray.Core;

/// <summary>Terminals that hibernate, and what each one had going on, for a restart of the computer.</summary>
public sealed partial class Hub
{
    /// <summary>The CLIs that say when they are free, show what they left running and open the same conversation again.</summary>
    internal static readonly string[] Hibernate = ["claude", "codex", "opencode", "qwen", "grok"];

    private readonly Hibernation _hibernation;
    private readonly Pledges _pledges;
    private readonly HashSet<string> _held = [];
    private readonly Dictionary<int, (DateTime Started, bool Busy)> _seen = [];
    private DateTime _nextSeen = DateTime.UtcNow.AddSeconds(20), _nextRest = DateTime.UtcNow.AddMinutes(1);
    private int _seeing;

    private Hibernation NewHibernation() => new(_store)
    {
        After = () => TimeSpan.FromMinutes(_settings.HibernateAfter),
        Open = () =>
        {
            lock (_lock)
            {
                if (_restoring || _closing) return [];
                _live = _terminals.Scan();
                return _saved.Where(s => s is { Hibernates: true, Host: null } && Hibernate.Contains(s.Cli)).Select(s => (s.Id, Live: _live.FirstOrDefault(l => l.TrayId == s.Id))).Where(x => x.Live is not null).ToDictionary(x => x.Id, x => x.Live!);
            }
        },
        Look = Needed,
        Expects = id => _deliveries.Busy(id) || Starting(id),
        Hold = (id, on) => { lock (_held) if (on) _held.Add(id); else _held.Remove(id); },
        Close = Sleep,
    };

    /// <summary>Why a terminal has to stay open, or null. What cannot be read is a reason too.</summary>
    private (string? Why, string Print) Needed(string id, LiveSession l)
    {
        if (_terminals.Find(id) is not (var w and not 0)) return ("it has no window of its own", "");
        SavedSession? saved;
        lock (_lock) saved = _saved.FirstOrDefault(s => s.Id == id);
        // Who opened it is not a person, so nobody left that window there to come back to it.
        var opened = saved?.OpenedBy is not null;
        var visible = Desktop.Current.IsWindowVisible(w);
        if (visible && !opened) return ("its window is open", "");
        if (visible && Desktop.Current.InFront(w)) return ("its window is in front", "");
        // Before its first question is over, the program does not say which conversation it is in.
        if ((l.SessionId ?? (opened ? saved!.SessionId : null)) is not { } session) return ("its conversation is not known", "");
        string print;
        if (l.Cli == "claude")
        {
            if (_answers.FileOf("claude", session, l.ConfigFolder) is { } record && visible && LastSpoke.In(record) != true) return ("its window is open", ""); // the person spoke at it
            if (l.Status == "waiting" && opened)
            {
                // A question in the middle of a turn is part of the work. One that came after it, or before any, has nobody waiting for its answer.
                var task = _deliveries.Tasks().GetValueOrDefault(id)?.State;
                if (task is "queued" or "working" or "asking" || _answers.FileOf("claude", session, l.ConfigFolder) is not { } last) return ("it waits for you", "");
                if (!Forgotten(last, l.Started)) return ("it waits for you", "");
                if (_pledges.Of(l, out var known) is { } left) return (left, "");
                if (!known && l.SessionId is not null) return ("its record cannot be read", "");
                return Later(l) is { } runs ? ($"{runs} still runs in it", "") : (null, $"{session}|waiting|{l.StatusAt}|{Pledges.Touched(last).Ticks}");
            }
            if (!l.Ready || l.Status != "idle") return (l.Status == "waiting" ? "it waits for you" : "it is not free", "");
            if (l.Background) return ("something runs in the background", "");
            if (_answers.FileOf("claude", session, l.ConfigFolder) is not { } file) return ("its conversation is not on disk", "");
            if (_pledges.Of(l, out var readable) is { } pledge) return (pledge, "");
            if (!readable) return ("its record cannot be read", "");
            print = $"{session}|{l.StatusAt}|{Pledges.Touched(file).Ticks}";
        }
        else
        {
            if (visible) return ("its window is open", "");
            var (status, background, screen) = _terminals.OnScreen(l);
            if (status != "idle") return ("it is not free", "");
            if (background) return ("something runs in the background", "");
            // With two of the same CLI in one folder, which conversation is in each is a guess.
            bool alone;
            lock (_lock) alone = l.Cli is "qwen" or "grok" || Conversations.IdIn(l.Args) == session || _live.Count(x => x.Cli == l.Cli && x.Remote is null && x.Folder.Equals(l.Folder, StringComparison.OrdinalIgnoreCase)) == 1;
            if (!alone) return ("another one in this folder may have its conversation", "");
            if (l.Cli is "qwen" or "grok" && _answers.FileOf(l.Cli, session, null) is null) return ("its conversation is not on disk", "");
            print = $"{session}|{screen}";
        }
        if (Later(l) is { } program) return ($"{program} still runs in it", "");
        if (Desktop.Current.Caret(w, l.Pid) is not var (column, above, line)) return ("its cursor cannot be read", "");
        return ScreenState.Empty(l.Cli, column, above, line) ? (null, print) : ("there is something typed and not sent", "");
    }

    private async Task<bool> Sleep(string id, LiveSession l)
    {
        string? asked;
        SavedSession? s;
        lock (_lock)
        {
            if (_closing || (s = _saved.FirstOrDefault(x => x.Id == id)) is null || _terminals.Find(id) is not (var w and not 0)) return false;
            // On disk before it closes: from here on, this is all that is known of its conversation.
            (s.SessionId, s.Asleep) = (l.SessionId ?? s.SessionId, true);
            SaveSaved();
            asked = _approvals.Asking(l);
            Desktop.Current.Close(w);
        }
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            lock (_lock) _live = _terminals.Scan();
            if (_live.Any(x => x.TrayId == id)) continue;
            lock (_lock) _open.Sessions.RemoveAll(o => o.Id == id); // it does not come back by itself after a restart
            if (asked is not null) _ = Task.Run(() => Lapsed(asked, s.Name));
            Changed?.Invoke();
            return true;
        }
        lock (_lock) { s.Asleep = false; SaveSaved(); }
        return false;
    }

    private static string? Later(LiveSession l) => Desktop.StartedLater(l.Pid, l.Started.ToUniversalTime(), Desktop.Current.Processes(), p => Desktop.Current.Details(p) is { } d ? d with { Started = d.Started.ToUniversalTime() } : null, l.ReadyAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(l.ReadyAt).UtcDateTime : null);

    /// <summary>Whether nobody waits for what is asked there.</summary>
    private bool Forgotten(string file, DateTime started)
    {
        try { return AgentTray.Core.Answers.Settled(file, started); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _store.LogOnce("the end of a turn", e); return false; }
    }

    private async Task Lapsed(string asked, string name)
    {
        try { await Inform(Texts.T($"The question *{asked}* expired. The work of *{name}* was over, so its terminal was closed. No option was chosen, and the conversation is kept.", $"A pergunta *{asked}* expirou. O trabalho de *{name}* já tinha acabado, então o terminal foi fechado. Nenhuma opção foi escolhida, e a conversa está guardada.")); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { _store.Log($"an expired question: {e.Message}"); }
    }

    private volatile List<string> _left = [];
    private volatile HashSet<string> _shown = [];
    private readonly Dictionary<(int, DateTime), DateTime> _alone = []; // since when nobody uses each one

    /// <summary>Closes the browsers that the tools of the agents left open. Those of the person are not looked at.</summary>
    private void Sweep()
    {
        var all = Desktop.Current.Processes();
        var orphans = Leftovers.Orphans(all, Desktop.Current.Details, DateTime.UtcNow);
        foreach (var gone in _alone.Keys.Except(orphans.Select(o => (o.Pid, o.Started))).ToList()) _alone.Remove(gone);
        foreach (var o in orphans)
        {
            // Another program may have gone on with it, or the person may be looking at it.
            var (titles, front) = Desktop.Current.BrowserUse(o.Argument);
            if (titles.Length > 0 && front || Browsers.Driven(o.Port) || !_alone.TryGetValue((o.Pid, o.Started), out var since)) { _alone[(o.Pid, o.Started)] = DateTime.UtcNow; continue; }
            if (DateTime.UtcNow - since >= Leftovers.Quiet && Leftovers.End(o.Pid, o.Started)) _store.Log($"browser {o.Pid} was left behind by a tool that ended: closed");
        }
        var after = TimeSpan.FromMinutes(_settings.HibernateAfter);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".real-browser", "profiles");
        List<string> left = [];
        foreach (var (profile, port, pid, started) in Leftovers.Driven(all, Desktop.Current.Details, folder))
        {
            _browsers.Rest($"{profile}|{pid}|{started.Ticks}", $"--user-data-dir={profile}", port, after);
            left.Add(Texts.T($"Chrome of real-browser ({Path.GetFileName(profile)})", $"Chrome do real-browser ({Path.GetFileName(profile)})") + (after > TimeSpan.Zero ? Texts.T($": closes after {(int)after.TotalMinutes} min without use", $": fecha após {(int)after.TotalMinutes} min sem uso") : ""));
        }
        _left = left;
    }

    private void Reveal(string id) { string? own; lock (_lock) own = _saved.FirstOrDefault(s => s.Id == id) is { } s ? LiveOf(s)?.TrayId : null; _terminals.Reveal(own ?? id); }

    private bool IsAsleep(string id) { lock (_lock) return _saved.Any(s => s.Id == id && s.Asleep) && !_live.Any(l => l.TrayId == id); }

    /// <summary>It is closing to hibernate: what comes for it waits until it is gone, and then opens it again.</summary>
    private LiveSession? Held(string id, LiveSession? l)
    {
        lock (_held) if (l is null || !_held.Contains(id)) return l;
        return new() { Pid = l.Pid, Cli = l.Cli, Folder = l.Folder, Args = l.Args, TrayId = l.TrayId, Started = l.Started, SessionId = l.SessionId, ConfigFolder = l.ConfigFolder, Status = "working" };
    }

    /// <summary>The slow looks: at the screens of the CLIs that do not write their status, and at who may hibernate.</summary>
    private async Task Survey(List<LiveSession> live)
    {
        if (Interlocked.Exchange(ref _seeing, 1) == 1) return;
        try
        {
            if (DateTime.UtcNow >= _nextSeen && _settings is { RestoreSessions: true, ContinueWork: true })
            {
                foreach (var (l, status, background) in _terminals.OnScreens([.. live.Where(l => l is { Remote: null } && l.Cli != "claude")]))
                    lock (_seen) _seen[l.Pid] = (l.Started, background || status is "working" or "waiting");
                _terminals.Settle(live);
                lock (_seen) foreach (var gone in _seen.Keys.Where(p => !live.Any(l => l.Pid == p)).ToList()) _seen.Remove(gone);
                _nextSeen = DateTime.UtcNow.AddSeconds(9);
            }
            var browsers = BrowsersOf();
            _shown = [.. browsers.Keys.Where(_browsers.IsOpen)];
            foreach (var (key, b) in browsers)
            {
                bool busy;
                lock (_lock) busy = _agents.GetValueOrDefault(key)?.Working == true;
                await _browsers.Rest(key, b, busy, TimeSpan.FromMinutes(_settings.HibernateAfter));
            }
            if (DateTime.UtcNow >= _nextRest) { _nextRest = DateTime.UtcNow.AddMinutes(1); await _hibernation.Round(); Sweep(); }
        }
        catch (Exception e) { _store.Log($"survey: {e.Message}"); }
        finally { Volatile.Write(ref _seeing, 0); }
    }

    /// <summary>In the middle of a turn, stopped in it at a question, or free with something of its own still going on: a command, a monitor, a schedule, a goal.</summary>
    internal static bool InWork(LiveSession l, bool seen, string? pledge) => l is { Remote: null, SessionId: not null } && (l.Cli == "claude" ? l.Status is "working" or "waiting" || l.Background || pledge is not null : seen);

    private bool InWork(LiveSession l)
    {
        bool seen;
        lock (_seen) seen = _seen.TryGetValue(l.Pid, out var s) && s.Started == l.Started && s.Busy;
        return InWork(l, seen, _pledges.Of(l, out _));
    }
}
