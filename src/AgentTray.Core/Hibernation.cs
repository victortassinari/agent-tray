namespace AgentTray.Core;

/// <summary>
/// Ends the program of a terminal that nobody has used for a while, to give its memory back. The conversation stays on disk, and the next message, or the
/// person, opens it again there. In doubt, it stays open.
/// </summary>
internal sealed class Hibernation(Store store)
{
    /// <summary>The ones that may hibernate, by id, and that are open.</summary>
    internal required Func<Dictionary<string, LiveSession>> Open { get; init; }
    /// <summary>How long without use. Zero: never.</summary>
    internal required Func<TimeSpan> After { get; init; }
    /// <summary>Why it has to stay open, or null; and something that changes whenever it is used.</summary>
    internal required Func<string, LiveSession, (string? Why, string Print)> Look { get; init; }
    /// <summary>Whether a message is on its way there. Asked after <see cref="Hold"/>, when no other begins.</summary>
    internal required Func<string, bool> Expects { get; init; }
    /// <summary>Keeps messages from being typed there, or lets them.</summary>
    internal required Action<string, bool> Hold { get; init; }
    /// <summary>Closes it. False when it did not close.</summary>
    internal required Func<string, LiveSession, Task<bool>> Close { get; init; }
    internal TimeSpan Breath { get; init; } = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, (int Pid, DateTime Since, string Print)> _quiet = [];
    private readonly Dictionary<string, string> _why = [];
    private readonly SemaphoreSlim _one = new(1);

    /// <summary>Called every minute or so. The time without use is what was seen from here: it starts again when Agent Tray does.</summary>
    internal async Task Round()
    {
        if (!_one.Wait(0)) return;
        try
        {
            var open = After() > TimeSpan.Zero ? Open() : [];
            foreach (var gone in _quiet.Keys.Where(id => !open.ContainsKey(id)).ToList()) { _quiet.Remove(gone); _why.Remove(gone); }
            foreach (var (id, live) in open)
                try { await One(id, live); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { _quiet.Remove(id); store.Log($"hibernation of {id}: {e.Message}"); }
        }
        finally { _one.Release(); }
    }

    private async Task One(string id, LiveSession live)
    {
        var now = DateTime.UtcNow;
        var (why, print) = Look(id, live);
        why ??= Expects(id) ? "a message" : null;
        if (why is null) _why.Remove(id);
        else if (_why.GetValueOrDefault(id) != why) store.Log($"terminal {id} stays open: {_why[id] = why}");
        if (why is not null || !_quiet.TryGetValue(id, out var q) || q.Pid != live.Pid || q.Print != print) { _quiet[id] = (live.Pid, now, print); return; }
        if (now - q.Since < After()) return;
        Hold(id, true);
        try
        {
            await Task.Delay(Breath); // whoever had just seen it free has begun to type by now
            if (Expects(id) || Look(id, live) is var again && (again.Why is not null || again.Print != print)) { _quiet[id] = (live.Pid, DateTime.UtcNow, print); return; }
            var closed = await Close(id, live);
            store.Log($"terminal {id} {(closed ? $"hibernates after {(int)(now - q.Since).TotalMinutes} minutes without use" : "did not close to hibernate")}");
            _quiet.Remove(id);
        }
        finally { Hold(id, false); }
    }
}
