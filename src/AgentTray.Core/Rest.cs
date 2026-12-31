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
        if (Desktop.Current.IsWindowVisible(w)) return ("its window is open", "");
        if (l.SessionId is not { } session) return ("its conversation is not known", "");
        string print;
        if (l.Cli == "claude")
        {
            if (!l.Ready || l.Status != "idle") return ("it is not free", "");
            if (l.Background) return ("something runs in the background", "");
            if (_answers.FileOf("claude", session, l.ConfigFolder) is not { } file) return ("its conversation is not on disk", "");
            if (_pledges.Of(l, out var readable) is { } pledge) return (pledge, "");
            if (!readable) return ("its record cannot be read", "");
            print = $"{session}|{l.StatusAt}|{Pledges.Touched(file).Ticks}";
        }
        else
        {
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
        if (Desktop.StartedLater(l.Pid, l.Started.ToUniversalTime(), Desktop.Current.Processes(), p => Desktop.Current.Details(p) is { } d ? d with { Started = d.Started.ToUniversalTime() } : null) is { } program) return ($"{program} still runs in it", "");
        if (Desktop.Current.Caret(w, l.Pid) is not var (column, above, line)) return ("its cursor cannot be read", "");
        return ScreenState.Empty(l.Cli, column, above, line) ? (null, print) : ("there is something typed and not sent", "");
    }

    private async Task<bool> Sleep(string id, LiveSession l)
    {
        SavedSession? s;
        lock (_lock)
        {
            if (_closing || (s = _saved.FirstOrDefault(x => x.Id == id)) is null || _terminals.Find(id) is not (var w and not 0)) return false;
            // On disk before it closes: from here on, this is all that is known of its conversation.
            (s.SessionId, s.Asleep) = (l.SessionId, true);
            SaveSaved();
            Desktop.Current.Close(w);
        }
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            lock (_lock) _live = _terminals.Scan();
            if (_live.Any(x => x.TrayId == id)) continue;
            lock (_lock) _open.Sessions.RemoveAll(o => o.Id == id); // it does not come back by itself after a restart
            Changed?.Invoke();
            return true;
        }
        lock (_lock) { s.Asleep = false; SaveSaved(); }
        return false;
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
                foreach (var l in live.Where(l => l is { Remote: null } && l.Cli != "claude"))
                {
                    var (status, background, _) = _terminals.OnScreen(l);
                    lock (_seen) _seen[l.Pid] = (l.Started, background || status is "working" or "waiting");
                }
                _terminals.Settle(live);
                lock (_seen) foreach (var gone in _seen.Keys.Where(p => !live.Any(l => l.Pid == p)).ToList()) _seen.Remove(gone);
                _nextSeen = DateTime.UtcNow.AddSeconds(9);
            }
            foreach (var (key, b) in BrowsersOf())
            {
                bool busy;
                lock (_lock) busy = _agents.GetValueOrDefault(key)?.Working == true;
                await _browsers.Rest(key, b, busy, TimeSpan.FromMinutes(_settings.HibernateAfter));
            }
            if (DateTime.UtcNow >= _nextRest) { await _hibernation.Round(); _nextRest = DateTime.UtcNow.AddMinutes(1); }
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
