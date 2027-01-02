using System.Net.NetworkInformation;

namespace AgentTray.Core;

/// <summary>After a restart of the computer: waits for what the terminals need, opens them, and tells the owner how it went.</summary>
public sealed partial class Hub
{
    /// <summary>Tries until it works or the time ends.</summary>
    internal static async Task<bool> Until(Func<Task<bool>> ready, TimeSpan limit, TimeSpan step, CancellationToken end)
    {
        for (var start = DateTime.UtcNow; ;)
        {
            try { if (await ready()) return true; }
            catch (Exception e) when (e is not OperationCanceledException) { /* not yet, whatever the reason: the time is the limit */ }
            if (DateTime.UtcNow - start > limit) return false;
            await Task.Delay(step, end);
        }
    }

    /// <summary>One step of the return. What goes wrong in it is written down and does not keep the next ones from being done: only the end of the program does.</summary>
    internal static async Task Stage(string what, Func<Task> step, Store store, CancellationToken end)
    {
        try { await step(); }
        catch (Exception e) when (e is not OperationCanceledException || !end.IsCancellationRequested) { store.Log($"restore, {what}: {e}"); }
    }

    private Task Stage(string what, Func<Task> step) => Stage(what, step, _store, _end.Token);

    /// <summary>A network with a way out. Nothing is sent to find that out.</summary>
    private static bool Online() => NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
        && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)));

    /// <summary>In this order: the network, the courier, the browsers. Each one has a limit: a terminal without one of them is better than no terminal.</summary>
    private async Task Prepare()
    {
        await Task.Delay(TimeSpan.FromSeconds(10), _end.Token); // let the sign-in settle: PATH, other programs that restore terminals
        await Stage("the network", async () =>
        {
            if (!await Until(() => Task.FromResult(Online()), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(3), _end.Token)) _store.Log("restore: no network after 5 minutes; going on without it");
        });
        await Stage("the courier", async () =>
        {
            var courier = new Courier(_settings.CourierFolder, _store);
            if (courier.Installed && !await Until(async () => { await courier.Conversations(); return true; }, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(5), _end.Token)) _store.Log("restore: the courier did not answer in 3 minutes; going on without it");
        });
        foreach (var key in _open.Browsers)
            await Stage($"the browser of {key}", async () => { if (BrowsersOf().TryGetValue(key, out var b)) await _browsers.Show(key, b, false); });
    }

    /// <summary>The browsers that agents and groups may have, by their key.</summary>
    private Dictionary<string, BrowserConfig> BrowsersOf()
    {
        lock (_lock)
            return _agents.Values.Where(a => a.Config.Browser is { Enabled: true }).Select(a => (Key: a.Id, a.Config.Browser))
                .Concat(_settings.Groups.Where(g => g.Browser is { Enabled: true }).Select(g => (Key: "group-" + Store.Slug(g.Name), g.Browser))).DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.Browser!);
    }

    /// <summary>
    /// The terminals of this computer come first, one at a time. The ones of others are tried all together, and nobody waits for them: one that is off
    /// would hold the second chance of the rest, and the report. <paramref name="wanted"/> is asked about each one in turn.
    /// </summary>
    internal static async Task Bring(IEnumerable<SavedSession> list, Func<SavedSession, bool> wanted, Func<SavedSession, Task> here, Func<SavedSession, Task> far)
    {
        foreach (var s in list.OrderBy(s => s.Host is not null).ToList())
            if (!wanted(s)) continue;
            else if (s.Host is null) await here(s);
            else _ = Task.Run(() => far(s), CancellationToken.None);
    }

    /// <summary>
    /// Opens again what ends right after it opens. True when it stayed, or when it is no longer ours to try: the person opened it by hand meanwhile, or gave
    /// up on it. Then its window is left alone.
    /// </summary>
    internal static async Task<bool> Insist(Func<Task> open, Func<bool> stayed, Func<bool> ours, Action clear, int times, TimeSpan wait, CancellationToken end)
    {
        for (var i = 0; i < times; i++)
        {
            await open();
            await Task.Delay(wait, end);
            if (stayed() || !ours()) return true;
            clear();
        }
        return false;
    }

    private bool IsBack(SavedSession s) { lock (_lock) return (_live = _terminals.Scan()).Any(l => IsOpen(s, l)); }

    /// <summary>One that ended right after it opened gets other chances: right after the sign-in, something it needs may not be there yet.</summary>
    private async Task Again(List<SavedSession> opened)
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), _end.Token);
            var gone = opened.Where(s => s.Host is null && !WasClosed(s.Id) && !IsBack(s)).ToList();
            if (gone.Count == 0) return;
            foreach (var s in gone.Where(s => !Starting(s.Id) && !WasClosed(s.Id))) // the person has just opened that one by hand
            {
                if (_terminals.Find(s.Id) is var w and not 0) Desktop.Current.Close(w);
                _store.Log($"restore {s.Name}: it did not stay open; once more");
                try { await OpenTerminal(s, !_settings.RestoreHidden); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { _store.Log($"restore {s.Name}: {e.Message}"); }
            }
        }
    }

    /// <summary>
    /// These did not come back: they stay in the window, closed, to be opened by hand, and are tried again at the next restart. One without a known
    /// conversation would open empty, where there is nothing to go on with.
    /// </summary>
    internal void NotBack(List<SavedSession> gone)
    {
        if (gone.Count == 0) return;
        foreach (var s in gone.Where(s => s.SessionId is null)) _deliveries.Leave(s.Id);
        lock (_lock)
        {
            _open.Missing = [.. _open.Missing.Union(gone.Select(s => s.Id))];
            _saved.AddRange(gone.Where(s => !_saved.Any(x => x.Id == s.Id)));
            SaveSaved();
        }
        Changed?.Invoke();
    }

    /// <summary>Tells the owner, in the conversation of the approvals, what came back and what did not.</summary>
    private async Task Report(List<SavedSession> all, Dictionary<string, string> failed, List<string> told)
    {
        try
        {
            List<string> expired = [];
            await Stage("the accounts", async () => { if (all.Any(s => s is { Cli: "claude", Account: not null })) expired = await Accounts.Expired(); });
            await Until(() => Task.FromResult(_deliveries.StillCut(told).Count == 0), TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(3), _end.Token);
            all = [.. all.Where(s => !WasClosed(s.Id))]; // whoever closed it knows
            if (all.Count == 0) return;
            var back = all.Where(IsBack).ToList();
            Dictionary<string, string> why;
            lock (failed) why = new(failed);
            var text = Summary(all, back, why, told, _deliveries.StillCut(told), expired);
            _store.Log("restore: " + text.ReplaceLineEndings(" | "));
            if (_settings.Approvals is not { } place) return;
            var courier = new Courier(_settings.CourierFolder, _store);
            if (!await Inform(t => courier.Notify(Texts.T("restart", "reinicio"), place.Conversation, null, t, false), text, Brief(all.Count, back.Count), _store, TimeSpan.FromHours(2), TimeSpan.FromSeconds(30), _end.Token)) _store.Log("restore: the owner could not be told");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _store.Log($"restore, telling the owner: {e.Message}"); }
    }

    /// <summary>
    /// Tries until it goes out or the time ends. A text that the courier refuses will never go, as when the name of a terminal looks like a password:
    /// then the owner hears the <paramref name="brief"/> one, that has nothing of the kind. False when they heard neither.
    /// </summary>
    internal static async Task<bool> Inform(Func<string, Task<bool>> send, string text, string brief, Store store, TimeSpan limit, TimeSpan step, CancellationToken end, TimeSpan? unknownFor = null)
    {
        DateTime? unknown = null;
        foreach (var one in new[] { text, brief })
        {
            var sent = false;
            if (!await Until(async () =>
            {
                try { sent = await send(one); }
                catch (CourierRefused) { /* as when it is false */ }
                catch (CourierUnknown) when (DateTime.UtcNow - unknown >= (unknownFor ?? Courier.Starting)) { /* it had time to start */ }
                catch (Exception e) { unknown = e is CourierUnknown ? unknown ?? DateTime.UtcNow : null; throw; }
                return true;
            }, limit, step, end)) return false;
            if (sent) return true;
            store.Log(one == text ? "restore: the courier refused the text for the owner; a short one goes instead" : "restore: the courier refused the short text too");
        }
        return false;
    }

    /// <summary>Only the numbers.</summary>
    internal static string Brief(int all, int back) => Texts.T($"🔄 The computer restarted. Terminals back: {back}. Not back: {all - back}. See the details on the computer.",
        $"🔄 O computador reiniciou. Terminais que voltaram: {back}. Que não voltaram: {all - back}. Veja os detalhes no computador.");

    internal static string Summary(List<SavedSession> all, List<SavedSession> back, Dictionary<string, string> failed, List<string> told, List<string> cut, List<string> expired)
    {
        string Name(SavedSession s) => s.Name.Length > 0 ? s.Name : Path.GetFileName(s.Folder) is { Length: > 0 } n ? n : s.Folder;
        string Names(IEnumerable<SavedSession> l) => string.Join(", ", l.Select(Name));
        var missing = all.Where(s => !back.Contains(s)).ToList();
        var lines = new List<string>
        {
            missing.Count == 0 ? Texts.T($"🔄 The computer restarted, and every terminal is back ({back.Count}).", $"🔄 O computador reiniciou e todos os terminais voltaram ({back.Count}).")
                : Texts.T($"🔄 The computer restarted. {back.Count} of {all.Count} terminals are back.", $"🔄 O computador reiniciou. Voltaram {back.Count} de {all.Count} terminais."),
        };
        if (back.Count > 0) lines.Add(Texts.T("✅ Back: ", "✅ Voltaram: ") + Names(back));
        if (back.Where(s => told.Contains(s.Id) && !cut.Contains(s.Id)).ToList() is { Count: > 0 } went) lines.Add(Texts.T("▶️ Told to go on: ", "▶️ Mandei continuar: ") + Names(went));
        if (back.Where(s => cut.Contains(s.Id)).ToList() is { Count: > 0 } busy) lines.Add(Texts.T("⏳ Not free yet; told to go on as soon as they are: ", "⏳ Ainda não ficaram livres; mando continuar assim que ficarem: ") + Names(busy));
        foreach (var s in back.Where(s => s.Omitted is { Count: > 0 })) lines.Add(Texts.T($"⚙️ {Name(s)} came back without {string.Join(", ", s.Omitted!)}: open it by hand if you need that.", $"⚙️ {Name(s)} voltou sem {string.Join(", ", s.Omitted!)}: abra à mão se precisar disso."));
        foreach (var s in missing) lines.Add(Texts.T($"❌ Not back: {Name(s)}. ", $"❌ Não voltou: {Name(s)}. ") + failed.GetValueOrDefault(s.Id, Texts.T("It opened and closed by itself.", "Abriu e fechou sozinho.")));
        // An e-mail does not go to a conversation.
        foreach (var a in expired.Where(a => all.Any(s => s.Cli == "claude" && s.Account == a)))
            lines.Add(Texts.T($"🔑 The account {(a.Contains('@') ? "of" : a + ", of")} {Names(all.Where(s => s.Cli == "claude" && s.Account == a))}, needs you to sign in again on the computer.", $"🔑 A conta {(a.Contains('@') ? "de" : a + ", de")} {Names(all.Where(s => s.Cli == "claude" && s.Account == a))}, precisa que você entre de novo no computador."));
        return string.Join("\n", lines);
    }
}
