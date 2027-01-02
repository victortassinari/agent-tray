using System.Diagnostics;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// The walls that the owner put between agents. They are checked here, where every command arrives, and not in what an agent is told. It is not a wall of the system:
/// a program with permission to run any command runs as the same person, and reads the same files.
/// </summary>
public sealed partial class Hub
{
    internal bool Walled => _settings.Walls is { Count: > 0 };

    /// <summary>What anyone may ask for when there are no walls: it gives nothing away.</summary>
    private static bool Free(string command) => command is "state" or "recent" or "models" or "quotas" or "conversations";

    /// <summary>The window of Agent Tray itself, where a person is. By where it is and not by its name: who started it does not matter, as with the panel.</summary>
    private static bool IsWindow(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return string.Equals(p.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory, "AgentTray.Window" + (OperatingSystem.IsWindows() ? ".exe" : "")), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    // ---------------------------------------------------------------- who is who

    /// <summary>One name for each: the window of an agent is the agent, and a terminal kept here is the one of the list.</summary>
    private string Named(string who)
    {
        if (!who.StartsWith(Walls.Terminal)) return who;
        var id = who[Walls.Terminal.Length..];
        if (_saved.Any(s => s.Id == id)) return who;
        if (_agents.Values.FirstOrDefault(a => TerminalId(a) == id) is { } a) return Walls.Agent + a.Id;
        return _saved.FirstOrDefault(s => LiveOf(s) is { } l && IdOf(l) == id) is { } kept ? Walls.Terminal + kept.Id : who;
    }

    /// <summary>It, who opened it, who opened that one... What one opens gets no further than itself.</summary>
    private List<string> Line(string who)
    {
        var all = new List<string>();
        var next = new Queue<string>([who]);
        while (next.TryDequeue(out var one))
        {
            if (all.Contains(one = Named(one))) continue;
            all.Add(one);
            if (one.StartsWith(Walls.Terminal) && _saved.FirstOrDefault(s => s.Id == one[Walls.Terminal.Length..]) is { } s)
                foreach (var before in (s.Line ?? []).Prepend(s.OpenedBy ?? "").Where(x => x.Length > 0)) next.Enqueue(before);
        }
        return all;
    }

    private string GroupIn(SavedSession s) => Known(s.Group) is { Length: > 0 } g ? g : GroupOf(s.Folder);

    private string GroupOfWho(string who)
    {
        var id = who[(who.IndexOf(':') + 1)..];
        if (who.StartsWith(Walls.Agent)) return _agents.TryGetValue(id, out var a) ? Known(a.Config.Group) : "";
        return _saved.FirstOrDefault(s => s.Id == id) is { } s ? GroupIn(s) : LiveBy(id) is { } l ? GroupIn(AsSaved(l)) : "";
    }

    /// <summary>What this caller may do there. With more than one above it, what all of them may.</summary>
    /// <param name="target">Empty for a group as a whole.</param>
    private Access Reaches(Caller by, string target, string? group = null)
    {
        lock (_lock)
        {
            if (target.Length > 0) target = Named(target);
            group ??= GroupOfWho(target);
            var openers = target.Length > 0 ? Line(target) : [];
            var may = Access.All;
            var walls = _settings.Walls ?? []; // the owner may take them all away in the middle
            foreach (var who in by.All.SelectMany(c => Line(c.Who)).Distinct().Where(w => w != target))
                may &= Walls.Between(walls, who, GroupOfWho(who), target, group, openers.Contains(who));
            return may;
        }
    }

    /// <summary>Some wall is in front of this one, so what reaches everybody at once is not for it.</summary>
    private bool Restricted(Caller by) => (_settings.Walls ?? []).Any(w => (w.Of.StartsWith(Walls.Group) ? Reaches(by, "", w.Of[Walls.Group.Length..]) : Reaches(by, w.Of)) != Access.All);

    private bool IsOne(Caller by, string target) { lock (_lock) return by.All.Any(c => Named(c.Who) == Named(target)); }

    /// <summary>The ones that an id of a command may be: an agent, a terminal, or the terminal of a task. Both, when an agent is called as a terminal: some commands look for the one and some for the other.</summary>
    private List<string> Meant(string id)
    {
        if (_deliveries.TerminalOfTask(id) is { } its) id = its;
        lock (_lock)
        {
            List<string> all = _agents.ContainsKey(id) ? [Walls.Agent + id] : [];
            if (all.Count == 0 || _saved.Any(s => s.Id == id) || LiveBy(id) is not null) all.Add(Named(Walls.Terminal + Target(id).Session.Id));
            return all;
        }
    }

    /// <summary>A name that is of something this one may not see, and that it would hear of in the reason of a refusal.</summary>
    private bool Hidden(Caller by, string name)
    {
        var id = name.StartsWith(Walls.Terminal) ? name[Walls.Terminal.Length..] : name;
        lock (_lock)
            return _agents.Values.Any(a => (a.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || a.Config.Name.Equals(id, StringComparison.OrdinalIgnoreCase)) && !Reaches(by, Walls.Agent + a.Id).HasFlag(Access.See))
                || (_saved.Any(s => s.Id == id) || LiveBy(id) is not null) && !Reaches(by, Walls.Terminal + id).HasFlag(Access.See);
    }

    /// <summary>As a route and a schedule say it: the id of an agent, or "terminal:id".</summary>
    private static string Told(string agent) => agent.StartsWith(Walls.Terminal) ? agent : Walls.Agent + agent.ToLowerInvariant();

    /// <summary>Of whom a conversation of the past is: of the agent whose folder it was in, of a terminal kept here, or only of a group.</summary>
    private Access ReachesPast(Caller by, string? session, string folder)
    {
        lock (_lock)
        {
            var slash = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
            var may = _agents.Values.FirstOrDefault(a => session is not null && session.Equals(a.SessionId, StringComparison.OrdinalIgnoreCase) || slash.StartsWith(a.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) is { } a ? Reaches(by, Walls.Agent + a.Id) : Reaches(by, "", GroupOf(folder));
            // A terminal had other conversations in its folder before the one that it has now.
            foreach (var s in _saved.Where(s => s.SessionId?.Equals(session, StringComparison.OrdinalIgnoreCase) == true || s.Host is null && Path.TrimEndingDirectorySeparator(s.Folder).Equals(slash[..^1], StringComparison.OrdinalIgnoreCase))) may &= Reaches(by, Walls.Terminal + s.Id);
            return may;
        }
    }

    // ---------------------------------------------------------------- before

    /// <summary>Refuses what a wall does not let through. What may not be seen is refused as if it were not there.</summary>
    private void Wall(Caller by, Request r)
    {
        if (r.Command == "settings") { WallSettings(by, r); return; }
        if (!Walled) return;
        var id = r.Id ?? "";
        void Needs(Access may, Access what, string no)
        {
            if (!may.HasFlag(Access.See)) throw new ArgumentException(no);
            if ((may & what) != what) throw new UnauthorizedAccessException($"The owner does not let you {(what.HasFlag(Access.Meddle) ? "open, command or change" : what == Access.Talk ? "talk to" : "see what is done by")} this one. Ask the owner.");
        }
        void Any(Access what) { foreach (var it in Meant(id)) Needs(Reaches(by, it), what, $"There is no terminal {id}. See: atray list"); }
        void AnAgent(Access what) => Needs(Reaches(by, Walls.Agent + AgentOf(id).Id), what, $"There is no agent called {id}.");
        void InGroup(string group, string? no = null)
        {
            no ??= $"There is no group called {group}.";
            if (group.Length > 0 && Known(group).Length == 0 && Restricted(by)) throw new ArgumentException(no); // as one that it may not see
            Needs(Reaches(by, "", Known(group)), Access.Meddle, no);
        }
        // Who takes a conversation from another, or listens to it too, hears what is said to them.
        void Conversation(string? account, string? conversation)
        {
            if (string.IsNullOrEmpty(conversation) && account is null) return;
            List<string> has;
            lock (_lock) has = [.. _settings.Routes.Where(x => x.Conversation == (conversation ?? "") && (account is null || x.Account == account) && x.Agent.Length > 0).Select(x => Told(x.Agent)), .. _agents.Values.Where(a => conversation is { Length: > 0 } && a.Config.Inbox?.Conversation == conversation).Select(a => Walls.Agent + a.Id)];
            if (has.Any(x => !Reaches(by, x).HasFlag(Access.Meddle))) throw new UnauthorizedAccessException("The owner does not let you change who answers this conversation. Ask the owner.");
        }
        switch (r.Command)
        {
            case "state" or "recent" or "models" or "quotas" or "conversations" or "messages" or "stats" or "scheduled" or "question" or "reach": break; // what is theirs to see is chosen after
            case "send": Any(Access.Talk); break;
            case "ask": AnAgent(Access.Talk); break;
            case "task":
                // The answer to what it asked for itself is its own.
                if (_deliveries.GiverOf(id) is { } giver && by.All.Any(c => c.Who == giver)) break;
                Any(Access.Watch);
                break;
            case "peek": Any(Access.Watch); break;
            case "view": Any(Access.Watch | Access.Meddle); break;
            case "show" or "hide" or "close" or "stop": Any(Access.Meddle); break;
            case "forget":
                Any(Access.Meddle);
                // On which side a terminal is, and the ones that it opened, is written in what would be forgotten.
                lock (_lock)
                    if (LiveBy(id) is not null || Starting(id) || WindowOf(id) != 0 || _saved.Any(s => s.Id != id && (s.OpenedBy == Walls.Terminal + id || s.Line?.Contains(Walls.Terminal + id) == true)))
                        throw OnlyOwner("forgets a terminal that is open, or that opened others");
                break;
            case "message" or "reply":
                if (_deliveries.TerminalOfMessage(id) is { } its && !IsOne(by, Walls.Terminal + its)) Needs(Reaches(by, Walls.Terminal + its), r.Command == "reply" ? Access.Meddle : Access.Watch, $"There is no message {id}.");
                break;
            case "agent": AnAgent(Access.Watch); break;
            case "new-conversation": AnAgent(Access.Meddle); break;
            case "browser" or "close-browser": 
                if (id.StartsWith(Walls.Group)) { InGroup(id[Walls.Group.Length..], $"There is no agent called {id}."); break; }
                AnAgent(Access.Meddle);
                // Its profile has the name of the agent, which may be the one that the profile of a group has.
                foreach (var g in _settings.Groups.Where(g => "group-" + Store.Slug(g.Name) == AgentOf(id).Id)) InGroup(g.Name, $"There is no agent called {id}.");
                break;
            case "save":
                Any(Access.Meddle);
                var (kept, _) = Target(id);
                if (r.Session is { } n && GroupIn(new() { Group = n.Group, Folder = kept.Folder }) != GroupIn(kept)) throw OnlyOwner("moves a terminal to another group");
                break;
            case "save-agent":
                AnAgent(Access.Meddle);
                if (r.Agent is { Name: { } called } && Namesake(called, AgentOf(id)) is { } other && Hidden(by, other)) throw new ArgumentException("This name is taken. Choose another one.");
                if (r.Agent is { } c && Known(c.Group) != Known(AgentOf(id).Config.Group)) throw OnlyOwner("moves an agent to another group");
                if (r.Agent?.Inbox is { } box && box.Conversation != AgentOf(id).Config.Inbox?.Conversation) Conversation(null, box.Conversation);
                break;
            case "create-agent":
                if (r.Agent is not { } made) break;
                if (made.Group.Trim().Length == 0) made.Group = Known(by.Group);
                InGroup(made.Group);
                if (Store.Slug(made.Name).StartsWith("group-")) throw new ArgumentException("With groups set apart, the name of an agent does not begin with group: the browsers of the groups are kept under it.");
                if (Known(made.Group) != Known(by.Group) && Restricted(by)) throw OnlyOwner("makes an agent in another group");
                if (Namesake(made.Name, null) is { } same && Hidden(by, same)) throw new ArgumentException("This name is taken. Choose another one.");
                Conversation(null, made.Inbox?.Conversation);
                break;
            case "open":
                if (r.Session is not { } s) break;
                // The one that it will be in, as it is worked out when it opens.
                if (s.Group.Length > 0) InGroup(s.Group);
                else if (Known(by.Group).Length == 0 && s.Host is null && GroupOf(Path.GetFullPath(s.Folder)) is { Length: > 0 } there) InGroup(there, "The owner does not let you open a terminal in this folder.");
                if (s.SessionId is { Length: > 0 } past)
                {
                    // Another conversation is all that was said in it. The folder in the request is only what who asks says.
                    string? folder;
                    lock (_lock) folder = _saved.FirstOrDefault(x => x.SessionId == past)?.Folder;
                    folder ??= Recent.FolderOf(past);
                    if (folder is null ? Restricted(by) : !ReachesPast(by, past, folder).HasFlag(Access.Watch | Access.Meddle)) throw new UnauthorizedAccessException("The owner does not let you open this conversation, or it is not known whose it is. Ask the owner.");
                }
                break;
            case "route":
                if (r.Route is not { } route) break;
                Conversation(route.Account, route.Conversation);
                if (route.Agent.StartsWith(Walls.Terminal)) { id = route.Agent[Walls.Terminal.Length..]; Any(Access.Meddle); }
                else if (route.Agent.Length > 0) { id = route.Agent; AnAgent(Access.Meddle); }
                break;
            case "schedule" or "unschedule" or "routine":
                if (r.Command == "schedule" && r.Schedule?.Agent?.Trim() is { Length: > 0 } asked && Hidden(by, asked)) throw new ArgumentException($"There is no agent called {asked}.");
                if ((r.Command == "schedule" ? TargetOf(r.Schedule?.Agent, by) : _agenda.Get(id)?.Agent) is not { } who || IsOne(by, Told(who))) break;
                Needs(Reaches(by, Told(who)), Access.Meddle, r.Command != "schedule" ? $"There is no scheduled task {id}." : $"There is no agent called {(r.Schedule?.Agent ?? who).Trim()}.");
                break;
            // All the rest reaches everybody, or is new and nobody thought of it here.
            default: if (Restricted(by)) throw new UnauthorizedAccessException("This reaches what the owner set apart from you. Ask the owner."); break;
        }
    }

    private static UnauthorizedAccessException OnlyOwner(string what) => new($"With groups set apart, only the owner {what}.");

    /// <summary>
    /// Whether it is the person. An agent with full permission may enter the web panel with a code that it asked for, so what comes from a browser counts by who got its code, also while the panel is ending and its
    /// process is not known any more. And in Linux it may type in a plain shell that Agent Tray opened, where no agent is seen above.
    /// </summary>
    private bool IsOwner(Request r, int caller)
    {
        if (r.Device is { } d) return _web.Owns(d);
        if (caller == 0) return true; // the menu, in this same program
        if (caller < 0 || caller == PanelPid || Desktop.Current.TerminalServer() is not { } ours) return false;
        var all = Desktop.Current.Processes(); // after that: one that ended meanwhile is not known
        return all.ContainsKey(caller) && !(ours > 0 && Desktop.Ancestors(caller, all).Contains(ours));
    }

    /// <summary>Only the person says between which accounts a conversation is copied. One group at a time, over the ones that there are now.</summary>
    private void Trust(Request r)
    {
        if (!r.Owner) throw new UnauthorizedAccessException("Only the owner says between which accounts a conversation is copied without asking: in the window, or in a terminal outside Agent Tray. In the web panel, it takes a browser that came in with a code given to you: open it from the window.");
        lock (_lock)
        {
            var all = (_settings.CopyBetween ?? []).ToList();
            int At(string name) => all.FindIndex(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var at = r.Id is { Length: > 0 } old ? At(old) : -1;
            if (r.Id is { Length: > 0 } && at < 0 || r.Trust is null && at < 0) throw new ArgumentException(Texts.T($"There is no group of accounts called {r.Id}.", $"Não há grupo de contas chamado {r.Id}."));
            if (r.Flag) all.RemoveAt(at);
            else if (r.Trust is null) all[at] = new() { Name = all[at].Name, Accounts = all[at].Accounts, Off = r.Text == "off" };
            else
            {
                var made = r.Trust!;
                if (string.IsNullOrWhiteSpace(made.Name)) throw new ArgumentException(Texts.T("The group needs a name.", "Falta o nome do grupo."));
                if (!made.Accounts.Any(a => a.Trim().Length > 0)) throw new ArgumentException(Texts.T("The group needs an account.", "Falta uma conta no grupo."));
                if (At(made.Name.Trim()) is >= 0 and var same && same != at) throw new ArgumentException(Texts.T("There is a group with this name: change that one.", "Já existe um grupo com esse nome: mude aquele."));
                if (at < 0) all.Add(made); else { made.Off = all[at].Off; all[at] = made; } // a screen that is old does not turn it on again
            }
            _settings.CopyBetween = AccountGroup.Clean(all);
            Store.Write(SettingsFile, _settings, FileJson.Default.Settings);
        }
        Changed?.Invoke();
    }

    /// <summary>The walls are of the owner, whatever the permission of who asks; and so is, while there are any, what decides on which side each one is.</summary>
    private void WallSettings(Caller by, Request r)
    {
        if (r.Settings is not { } n) return;
        static string Text(Settings s) => JsonSerializer.Serialize(s, FileJson.Default.Settings);
        if (n.Walls is not null && Text(new() { AgentsFolder = "", Walls = n.Walls }) != Text(new() { AgentsFolder = "", Walls = _settings.Walls ?? [] })) throw new UnauthorizedAccessException("Only the owner changes what agents may do with each other.");
        n.Walls = null; // as they are when this is saved
        if (!Walled) return;
        var seen = Seen(by);
        if (r.Text is { Length: > 0 } || Text(new() { AgentsFolder = "", Groups = n.Groups }) != Text(new() { AgentsFolder = "", Groups = seen.Groups })) throw OnlyOwner("changes the groups");
        if (Text(new() { AgentsFolder = "", Routes = n.Routes }) != Text(new() { AgentsFolder = "", Routes = seen.Routes })) throw new UnauthorizedAccessException("With groups set apart, who answers a conversation is changed with atray route.");
        (n.Groups, n.Routes) = (_settings.Groups, _settings.Routes); // what it was not shown is still there
        if (Restricted(by) && (n.AgentsFolder, n.CourierFolder, n.Approvals?.Account, n.Approvals?.Conversation, n.TrustFolders, n.WebPanel, n.WebPort, string.Join(' ', n.WebHosts))
            != (_settings.AgentsFolder, _settings.CourierFolder, _settings.Approvals?.Account, _settings.Approvals?.Conversation, _settings.TrustFolders, _settings.WebPanel, _settings.WebPort, string.Join(' ', _settings.WebHosts)))
            throw OnlyOwner("changes this setting");
    }

    /// <summary>An agent made by another is held by what holds that one.</summary>
    private void Inherit(Caller? by, string agent)
    {
        if (by is null || !Walled) return;
        lock (_lock)
        {
            var line = by.All.SelectMany(c => Line(c.Who)).ToList();
            // What holds the group of any of them does not hold another group: there it is said of the new one.
            var its = Walls.Group + (_agents.TryGetValue(agent, out var made) ? Known(made.Config.Group) : "");
            line.AddRange(line.Select(w => Walls.Group + GroupOfWho(w)).Where(g => g != its).Distinct().ToList());
            var more = (_settings.Walls ?? []).Where(w => line.Contains(w.From)).OrderBy(w => line.IndexOf(w.From)).DistinctBy(w => w.Of).Select(w => new Wall { Of = w.Of, From = Walls.Agent + agent, Allow = w.Allow }).ToList();
            if (more.Count == 0) return;
            // Another list: this one may be being read.
            _settings.Walls = [.. (_settings.Walls ?? []).Where(w => !more.Any(m => (m.Of, m.From) == (w.Of, w.From))), .. more];
            Store.Write(SettingsFile, _settings, FileJson.Default.Settings);
        }
    }

    // ---------------------------------------------------------------- after

    /// <summary>The settings as this one may see them. The walls themselves are not shown to who has one in front.</summary>
    private Settings Seen(Caller by)
    {
        var s = JsonSerializer.Deserialize(JsonSerializer.Serialize(_settings, FileJson.Default.Settings), FileJson.Default.Settings)!;
        if (!Restricted(by)) return s;
        (s.Walls, s.CopyBetween) = (null, null);
        s.Groups = [.. s.Groups.Where(g => by.All.Any(c => GroupOfWho(Named(c.Who)) == g.Name) || Reaches(by, "", g.Name).HasFlag(Access.See))];
        s.Routes = [.. s.Routes.Where(x => x.Agent.Length > 0 && Reaches(by, Told(x.Agent)).HasFlag(Access.See))];
        return s;
    }

    /// <summary>Takes from an answer what is of others.</summary>
    private Response Shown(Caller by, Request r, Response a)
    {
        if (!Walled || !a.Ok || !Restricted(by)) return a;
        bool May(string who, Access what) => Reaches(by, who).HasFlag(what);
        Dictionary<string, string?> openers;
        lock (_lock) openers = _saved.DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => s.OpenedBy);
        if (a.State is { } v)
        {
            (v.Settings, v.InboxProblem, v.Browsers) = (Seen(by), "", []);
            v.Items = [.. v.Items.Where(i => May(Of(i), Access.See))];
            foreach (var i in v.Items.Where(i => !May(Of(i), Access.Watch))) (i.Detail, i.Task, i.Since, i.Used, i.Queued, i.MemoryMb, i.Flags, i.Omitted, i.OpenedBy, i.Why) = ("", null, null, null, 0, 0, null, null, null, null);
            foreach (var i in v.Items.Where(i => i.OpenedBy is not null)) if (openers.GetValueOrDefault(i.Id) is { } opener && !May(opener, Access.See)) i.OpenedBy = null;
            static string Of(ItemView i) => (i.Kind == "agent" ? Walls.Agent : Walls.Terminal) + i.Id;
        }
        if (a.Recent is { } recent) a.Recent = [.. recent.Where(x => ReachesPast(by, x.SessionId, x.Folder).HasFlag(Access.Watch))];
        if (a.Conversations is { } talks) a.Conversations = [.. talks.Where(c => string.IsNullOrEmpty(c.Agent) || May(Told(c.Agent), Access.See))];
        if (a.Scheduled is { } tasks) { a.Scheduled = [.. tasks.Where(t => May(Told(t.Agent), Access.Watch))]; a.Text = _agenda.Listed(a.Scheduled); }
        return a;
    }

    /// <summary>Of whom a step or a number is: null is for everybody. Who is not known any more is of nobody that this one may watch.</summary>
    private Func<string, bool>? Watchable(Caller? by)
    {
        if (by is null || !Walled || !Restricted(by)) return null;
        var known = new Dictionary<string, bool>();
        return who =>
        {
            who = who.StartsWith(Walls.Agent) ? who : Told(who);
            if (known.TryGetValue(who, out var may)) return may;
            bool there;
            lock (_lock) there = who.StartsWith(Walls.Agent) ? _agents.ContainsKey(who[Walls.Agent.Length..]) : _saved.Any(s => s.Id == who[Walls.Terminal.Length..]);
            return known[who] = there && Reaches(by, who).HasFlag(Access.Watch);
        };
    }

    /// <summary>For another program where agents meet, as a channel: what the one that runs it may do with the ones that run these processes.</summary>
    private Dictionary<string, List<string>> Reached(Caller? by, IEnumerable<string> pids)
    {
        var all = Desktop.Current.Processes();
        var r = new Dictionary<string, List<string>>();
        foreach (var pid in pids.Distinct().Take(200))
        {
            var may = Access.All;
            if (by is not null && Walled)
            {
                List<string> found;
                // By name too: who is not running now is still of the group it is in.
                lock (_lock) found = pid.StartsWith(Walls.Agent) ? _agents.ContainsKey(pid[Walls.Agent.Length..]) ? [pid] : []
                    : pid.StartsWith(Walls.Terminal) ? _saved.Any(s => s.Id == Named(pid)[Walls.Terminal.Length..]) || LiveBy(pid[Walls.Terminal.Length..]) is not null || Named(pid).StartsWith(Walls.Agent) ? [pid] : []
                    : int.TryParse(pid, out var n) && n > 0 && all.ContainsKey(n) ? [.. Above(n, all).Select(c => c.Who)] : [];
                foreach (var who in found) may &= Reaches(by, who);
                // Nobody knows who that is: it may be anyone that is set apart.
                if (found.Count == 0) may = !Restricted(by) ? Access.All : pid.Contains(':') ? Access.None : Reaches(by, "", "") & (Access.See | Access.Talk);
            }
            r[pid] = Walls.Write(may);
        }
        return r;
    }
}
