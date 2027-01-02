using System.Diagnostics;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>Everything the resident knows and does. The menu, the window and the command line only talk to it.</summary>
public sealed partial class Hub : IDisposable
{
    private readonly Store _store;
    private readonly Terminals _terminals;
    private readonly Browsers _browsers;
    private readonly Said _said;
    private readonly InWriting _inWriting;
    private readonly Speech _speech;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _opening = new(1);
    private readonly CancellationTokenSource _end = new();
    private readonly Dictionary<string, DateTime> _launched = [];
    private readonly Dictionary<string, DateTime> _goneSince = [];
    private Settings _settings;
    private List<SavedSession> _saved;
    private Dictionary<string, Agent> _agents = [];
    private readonly Dictionary<string, Inbox> _inboxes = [];
    private readonly Dictionary<string, Router> _routers = [];
    private List<LiveSession> _live = [];
    private OpenSnapshot _open;
    private readonly Deliveries _deliveries;
    private readonly Notices _notices;
    private readonly Marks _marks;
    private readonly Approvals _approvals;
    private readonly Copies _copies;
    private readonly SemaphoreSlim _copying = new(1);
    private readonly Orders _orders;
    private readonly Agenda _agenda;
    private int _ticking;
    private readonly Answers _answers = new();
    private readonly Dictionary<string, (DateTime At, List<string> List)> _models = [];
    private Task<List<QuotaView>>? _quotas;
    private DateTime _quotasAt;
    private Task? _counting;
    private DateTime _countedAt;
    private bool _restoring = true;
    private bool _closing;

    /// <summary>Something the person sees has changed.</summary>
    public event Action? Changed;
    /// <summary>Someone asked, from the command line, to end the program.</summary>
    public event Action? QuitAsked;

    public Hub(Store store)
    {
        (_store, _terminals, _browsers, _said) = (store, new(store), new(store), new(store));
        _settings = Store.Read(SettingsFile, FileJson.Default.Settings);
        _saved = Store.Read(SavedFile, FileJson.Default.ListSavedSession);
        _open = Store.Read(OpenFile, FileJson.Default.OpenSnapshot);
        (_web, _panel) = (new(store), new(store));
        _notices = new(store) { Send = async (id, text) =>
        {
            var gone = await new Courier(_settings.CourierFolder, _store).Warn(id, text);
            if (gone && _store.Trail.Last(id, 1).FirstOrDefault()?.From is { Length: > 0 } from) _said.Add(from[(from.IndexOf('/') + 1)..], Texts.T("notice", "aviso"), text);
            return gone;
        }, Readers = id => new Courier(_settings.CourierFolder, _store).Readers(id) };
        _marks = new((state, ids) => new Courier(_settings.CourierFolder, _store).Mark(state, ids), store);
        _deliveries = new(store)
        {
            Took = _answers.Took, Mark = _marks.Put, Warn = (d, text) => _notices.Add(d.Message.Id, d.Message.From, text, anyway: true),
            Look = id =>
            {
                LiveSession? l;
                lock (_lock) { _live = _terminals.Scan(); l = LiveBy(id); }
                return Held(id, l is null ? null : _terminals.WithStatus(l));
            },
            Asleep = IsAsleep,
            Open = async id =>
            {
                if (_restoring) return; // it is on its way
                lock (_shutting) if (_shutting.Contains(id)) return; // the person is closing it
                SavedSession? s;
                lock (_lock) s = _saved.FirstOrDefault(x => x.Id == id);
                if (s is null) { _deliveries!.Forget(id); return; }
                if (!Starting(id)) await OpenTerminal(s, false, fresh: s.SessionId is null);
            },
            Type = (l, text) => Desktop.Current.Type(_terminals.Find(l.TrayId ?? ""), l.Pid, text),
            Slip = (l, text) => l.Remote is null ? Desktop.Current.Slip(_terminals.Find(l.TrayId ?? ""), l.Pid, l.Cli, text) : Slipped.NotNow,
            Send = (d, text, voice) => new Courier(_settings.CourierFolder, _store).Say(TerminalOf(Deliveries.Prefix + d.Terminal)?.Name ?? "Agent Tray", "terminal", null, d.Message.Id, text, voice, () => d.Held = true),
            Said = (l, typed, when) => _answers.To(l, typed, when),
            Screen = l => Desktop.Current.Screen(_terminals.Find(l.TrayId ?? ""), l.Pid),
            Tell = Tell,
            ReceivedAfter = () => TimeSpan.FromSeconds(_settings.ReceivedAfter),
        };
        _pledges = new(l => _answers.FileOf("claude", l.SessionId!, l.ConfigFolder));
        _hibernation = NewHibernation();
        _copies = new(store)
        {
            NameOf = l => { lock (_lock) return AsSaved(l).Name is { Length: > 0 } n ? n : NameOf(l); },
            Groups = () => _settings.CopyBetween, Screen = l => Desktop.Current.Screen(_terminals.Find(l.TrayId ?? ""), l.Pid),
            Choose = (l, print, option) => Desktop.Current.Choose(_terminals.Find(l.TrayId ?? ""), l.Pid, print, option, l.Cli),
            Facts = l => AccountFacts.Read(l.SessionId is { Length: > 0 } id && Conversations.IsId(id) ? _answers.ClaudeFiles(id, l.ConfigFolder) : [], l.ConfigFolder),
        };
        _speech = new(store);
        _approvals = new(store)
        {
            Speaks = Speaks,
            Where = () => _settings.Approvals,
            Quiet = () => CourierSaid.Quiet(CourierFiles.Data, DateTime.Now.TimeOfDay),
            Spoke = (place, moment) => CourierSaid.Before(CourierFiles.Data, place.Conversation, moment),
            Written = (id, m) => _inWriting!.Waits(id) && _inWriting.Take(m with { For = Approvals.Signature, Project = $"question {id}" }),
            Send = async (project, answers, text, urgent) =>
            {
                var place = _settings.Approvals?.Conversation;
                var how = await new Courier(_settings.CourierFolder, _store).Hand(project, place, answers, text, urgent);
                if (how != Handover.Refused && place is not null) _said.Add(place, project, text);
                return how;
            },
            SendButtons = async (project, text, urgent, buttons) =>
            {
                var place = _settings.Approvals?.Conversation;
                var how = await new Courier(_settings.CourierFolder, _store).Hand(project, place, null, text, urgent, buttons);
                if (how != Handover.Refused && place is not null) _said.Add(place, project, text);
                return how;
            },
            SendSealed = (project, text, key) => new Courier(_settings.CourierFolder, _store).HandSealed(project, _settings.Approvals!.Conversation, text, key),
            Caret = l => Desktop.Current.Caret(_terminals.Find(l.TrayId ?? ""), l.Pid),
            Fill = (l, print, value) => Desktop.Current.Fill(_terminals.Find(l.TrayId ?? ""), l.Pid, print, value, l.Cli),
            Always = (l, print, which) => Desktop.Current.AnswerAlways(_terminals.Find(l.TrayId ?? ""), l.Pid, print, which),
            NameOf = l => { lock (_lock) return AsSaved(l).Name is { Length: > 0 } n ? n : NameOf(l); },
            Screen = l => Desktop.Current.Screen(_terminals.Find(l.TrayId ?? ""), l.Pid),
            Look = Again,
            Press = (l, print, yes) => Desktop.Current.Answer(_terminals.Find(l.TrayId ?? ""), l.Pid, print, yes),
            Copying = (l, c) => _copies.About(l, c),
            Choose = (l, print, option) => Desktop.Current.Choose(_terminals.Find(l.TrayId ?? ""), l.Pid, print, option, l.Cli),
            Calls = l => l is { Cli: "opencode", Remote: null, SessionId: { } open } ? _answers.Running(open) : l is { Cli: "claude" or "codex" or "qwen", Remote: null, SessionId: { } id } && _answers.FileOf(l.Cli, id, l.ConfigFolder) is { } file ? Pending.Read(l.Cli, file) : [],
            Deliver = (l, m) => { if (_deliveries.Add(l.TrayId!, m)) Changed?.Invoke(); },
            SendFile = (project, file, caption, _) => new Courier(_settings.CourierFolder, _store).HandFile(project, _settings.Approvals!.Conversation, file, caption),
            Reply = async (m, text) =>
            {
                if (await new Courier(_settings.CourierFolder, _store).Hand(Texts.T("approvals", "aprovacoes"), null, m.Message.Id, text, true) != Handover.Refused) _said.Add(m.Conversation, Texts.T("approvals", "aprovacoes"), text);
            },
        };
        _agenda = new(store)
        {
            Ask = AskScheduled, Place = () => _settings.Approvals?.Conversation, SummaryAt = () => _settings.SummaryAt, Open = () => _approvals.Open.Count,
            Ready = id => { lock (_lock) return id.StartsWith(Deliveries.Prefix) ? _saved.Any(s => Deliveries.Prefix + s.Id == id) : _agents.GetValueOrDefault(id) is { Problem: null }; },
            Cap = CapOf, Barred = BarredNow, Busy = StillAt, Check = RunCheck, Alone = RunsAlone, RunAlone = RunWithModel, Total = who => _store.Usage.Today(who), Say = SayFor,
            Send = async text => { foreach (var part in Courier.Split(text, 1100)) if (!await Inform(part)) throw new InvalidOperationException("The summary was not sent: there is no conversation of the approvals, or the courier refused it."); },
            Spent = () => { lock (_lock) return [.. _agents.Values.Select(a => (a.Config.Name, a.Tokens))]; },
            NameOf = id => { lock (_lock) return _agents.TryGetValue(id, out var a) ? a.Config.Name : id.StartsWith(Deliveries.Prefix) ? _saved.FirstOrDefault(s => s.Id == id[Deliveries.Prefix.Length..])?.Name ?? id : id; },
        };
        _orders = new(store)
        {
            Schedule = OrderSchedule, Summary = OrderSummary,
            Where = () => _settings.Approvals, Items = () => View().Items, Requests = () => _approvals.Open, Stop = StopNow,
            Screen = id => Target(id).Live is { } l ? Desktop.Current.Screen(_terminals.Find(l.TrayId ?? ""), l.Pid) : "",
            TerminalAt = (account, talk) => { lock (_lock) return _settings.Routes.FirstOrDefault(r => r.Account == account && r.Conversation == talk && talk.Length > 0)?.Agent is { } to && to.StartsWith(Deliveries.Prefix) ? to[Deliveries.Prefix.Length..] : null; },
            Reply = async (m, text) =>
            {
                Task<Handover> Say(string what) => new Courier(_settings.CourierFolder, _store).Hand(Texts.T("orders", "comandos"), null, m.Message.Id, what, true);
                if (await Say(text) == Handover.Refused) await Say(Texts.T("A part of this is not shown here: it seems to have a password or personal data. See it on the computer.", "Uma parte disto não aparece aqui: parece ter senha ou dado pessoal. Veja no computador."));
            },
        };
        _inWriting = new(store)
        {
            Where = () => _settings.Approvals, Name = _approvals.Reserve, Speaks = Speaks,
            Send = async (project, text) => await new Courier(_settings.CourierFolder, _store).Hand(project, _settings.Approvals!.Conversation, null, text, false),
            Deliver = (id, m) => { if (_deliveries.Add(id, m)) Changed?.Invoke(); },
        };
    }

    /// <summary>What the owner wrote decides something, or answers a question: no agent gets it.</summary>
    internal bool Decides(Incoming m)
    {
        _speech.Hear(m);
        if (m.Sealed is null) return Answers(m);
        _approvals.Sealed(m);
        return true;
    }

    /// <summary>The language of the owner in the conversation of the approvals.</summary>
    private bool? Speaks() => _settings.Approvals is { } w ? _speech.In(w.Account, w.Conversation) : null;

    private bool Answers(Incoming m) => _orders.Take(m) || _inWriting.Take(m) || _approvals.Take(m);

    /// <summary>Says something to the owner, in the conversation of the approvals. It throws when it is worth trying again.</summary>
    private async Task<bool> Inform(string text)
    {
        if (_settings.Approvals?.Conversation is not { Length: > 0 } place) return false;
        var project = Texts.T("notice", "aviso");
        if (await new Courier(_settings.CourierFolder, _store).Hand(project, place, null, text, false) == Handover.Refused) return false;
        _said.Add(place, project, text);
        return true;
    }

    private string? AskScheduled(string id, QueuedMessage m)
    {
        if (id.StartsWith(Deliveries.Prefix)) return AskTerminal(id[Deliveries.Prefix.Length..], m);
        Agent? a;
        lock (_lock) a = _agents.GetValueOrDefault(id);
        if (a is null) return Texts.T("this agent is no longer here", "este agente não existe mais");
        if (a.Problem is not null) return Texts.T("the agent has a problem in its settings", "o agente está com problema na configuração");
        if (a.Config.Service is { Enabled: true }) return Texts.T("the agent now serves other people, and only answers", "o agente agora atende outras pessoas, e só responde");
        if (!a.Config.Enabled) return Texts.T("the agent is turned off", "o agente está desligado");
        // One that repeats does not ask the owner for more each time.
        if (m.Fresh && a.Spent) return Texts.T("the agent reached its limit of today", "o agente chegou ao limite de hoje");
        // For one that is "safe" itself this is what it always has; for another one it would mean only to talk.
        if (m.Permission is { } cap && (cap == Permissions.Full || cap == Permissions.Safe && a.Reach == Permissions.Safe)) m.Permission = null;
        a.Ask(m);
        return null;
    }

    private Agent Scheduler(string id)
    {
        var a = Working(id);
        return a.Config.Service is { Enabled: true } ? throw new ArgumentException("An agent that serves other people only answers: it has no schedule.") : a;
    }

    internal string OrderSchedule(string rest)
    {
        if (rest.Length == 0) return _agenda.Listed() + "\n" + Texts.T("To add: /schedule name 08:00 weekdays what to do, or /schedule name every 30m 09:00-18:00 weekdays what to do. Also: /schedule off id, on id, remove id.", "Para criar: /agenda nome 08:00 uteis o que fazer, ou /agenda nome a cada 30m 09:00-18:00 uteis o que fazer. Também: /agenda desligar id, ligar id, apagar id.");
        var words = rest.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
        if (words is [var verb, var id] && verb.ToLowerInvariant() is "remove" or "apagar" && words.Length == 2) { var gone = _agenda.Remove(words[1]); return Texts.T($"Taken away: {gone.Text}", $"Apagado: {gone.Text}"); }
        if (words.Length == 2 && words[0].ToLowerInvariant() is "on" or "off" or "ligar" or "desligar")
        {
            var on = words[0].ToLowerInvariant() is "on" or "ligar";
            var it = _agenda.Switch(words[1], on, "owner", DateTime.Now);
            return on ? Texts.T($"On: {it.Text}", $"Ligada: {it.Text}") : Texts.T($"Off: {it.Text}", $"Desligada: {it.Text}");
        }
        if (Agenda.Parse(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1..]) is not { Text.Length: > 0 } said) throw new ArgumentException(Texts.T("Write it like this: /schedule name 08:00 weekdays what to do", "Escreva assim: /agenda nome 08:00 uteis o que fazer"));
        var found = Orders.Find([.. View().Items.Where(i => i.Kind == "agent" || i.Saved)], words[0]);
        if (found is not [var who]) throw new ArgumentException(found.Count == 0 ? Texts.T($"There is no agent or terminal with that name. See /panel.", $"Não há agente nem terminal com esse nome. Veja /painel.") : Texts.T("More than one has that name. Write the id: ", "Mais de um tem esse nome. Escreva o id: ") + string.Join(", ", found.Select(i => i.Id)));
        // Without days, it is every day, and that word is already of what to do.
        var hours = said.Hours is { } h ? Agenda.Hours(h) : null;
        var target = TargetOf(who.Kind == "agent" ? who.Id : Deliveries.Prefix + who.Id, null);
        if (who.Kind == "agent") Scheduler(target);
        else lock (_lock) if (Untaken(_saved.First(s => s.Id == who.Id)) is { } no) throw new ArgumentException(no);
        var t = _agenda.Add(new ScheduledTask { Agent = target, At = said.At, From = hours?.From, To = hours?.To, Text = said.Text }, said.Days ?? "daily", DateTime.Now);
        return Texts.T($"🗓️ Scheduled ({t.Id}): {who.Name}, {Agenda.When(t)}. {t.Text}", $"🗓️ Agendado ({t.Id}): {who.Name}, {Agenda.When(t)}. {t.Text}");
    }

    internal string OrderSummary(string rest)
    {
        if (rest.Length > 0)
        {
            var at = rest.ToLowerInvariant() is "off" or "desligar" ? "" : Agenda.Time(rest) ?? throw new ArgumentException(Texts.T("Write it like this: /summary 19:00, or /summary off", "Escreva assim: /resumo 19:00, ou /resumo desligar"));
            lock (_lock) { _settings.SummaryAt = at; Store.Write(SettingsFile, _settings, FileJson.Default.Settings); }
            return at.Length == 0 ? Texts.T("There is no daily summary any more.", "O resumo diário está desligado.") : Texts.T($"📊 The summary comes every day at {at}, except when nothing happened.", $"📊 O resumo chega todo dia às {at}, menos quando nada aconteceu.");
        }
        List<(string, long)> spent;
        lock (_lock) spent = [.. _agents.Values.Select(a => (a.Config.Name, a.Tokens))];
        return _agenda.Summary(_store.Trail.Since(DateTimeOffset.Now.AddDays(-1)), [], _approvals.Open.Count, spent) ?? Texts.T("Nothing happened in the last 24 hours.", "Nada aconteceu nas últimas 24 horas.");
    }

    /// <summary>Stops an agent, or ends the turn of a terminal, for the owner who wrote from <paramref name="from"/>.</summary>
    private async Task<string> StopNow(ItemView i, string from)
    {
        if (i.Kind == "agent") return AgentOf(i.Id).Stop(by: from) ? Texts.T($"⏹️ {i.Name}: stopped.", $"⏹️ {i.Name}: parado.") : Texts.T($"💤 {i.Name} was not doing anything.", $"💤 {i.Name} não estava fazendo nada.");
        LiveSession? Now() => Target(i.Id).Live is { } l ? l.Cli == "claude" && l.Remote is null ? l : _terminals.WithStatus(l) : null;
        if (Now() is not { } live) return Texts.T($"💤 {i.Name} is closed.", $"💤 {i.Name} está fechado.");
        if (live.Status == "waiting") return Texts.T($"✋ {i.Name} is stopped at a question, and not working. Answer the question first.", $"✋ {i.Name} está parado numa pergunta, e não trabalhando. Responda a pergunta primeiro.");
        if (live.Status != "working") return Texts.T($"💤 {i.Name} was not doing anything.", $"💤 {i.Name} não estava fazendo nada.");
        // Nothing of the line is typed meanwhile: it would begin another turn, or be taken for what the CLI gave back to its box.
        await _deliveries.Halt(i.Id);
        try { return await Stopping(i, from, live, Now); }
        finally { _deliveries.Resume(i.Id); }
    }

    private async Task<string> Stopping(ItemView i, string from, LiveSession live, Func<LiveSession?> now)
    {
        // Another Esc in one that already stopped does something else, so there is a second one only where the CLI asks for it.
        for (var press = 0; press < (live.Cli == "opencode" ? 2 : 1); press++)
        {
            if (!Desktop.Current.Escape(_terminals.Find(live.TrayId ?? ""), live.Pid, live.Cli)) break;
            for (int n = 0, free = 0; n < (live.Cli == "opencode" && press == 0 ? 4 : 16); n++)
            {
                await Task.Delay(500);
                var seen = now();
                if (seen is null) return Texts.T($"💤 {i.Name} closed meanwhile.", $"💤 {i.Name} fechou enquanto isso.");
                if (seen.Status == "waiting") return Texts.T($"✋ {i.Name} stopped at a question. Answer the question first.", $"✋ {i.Name} parou numa pergunta. Responda a pergunta primeiro.");
                // Seen twice, and said by the CLI: a screen that is changing looks free.
                if (seen is not { Ready: true, Status: "idle" }) { free = 0; continue; }
                if (++free < 2) continue;
                var dropped = _deliveries.Stopped(i.Id, from);
                Changed?.Invoke();
                _store.Log($"terminal {i.Id}: stopped by the owner{(from.Length > 0 ? " from the phone" : "")}");
                var left = live.Cli is not "agy" && Desktop.Current.Caret(_terminals.Find(live.TrayId ?? ""), live.Pid) is var (column, above, line) && !ScreenState.Empty(live.Cli, column, above, line);
                return Texts.T($"⏹️ {i.Name}: stopped.", $"⏹️ {i.Name}: parado.") + (left ? Texts.T(" ⚠️ There is text in its box that was not sent: the next message would go together with it.", " ⚠️ Ficou um texto não enviado na caixa dele: a próxima mensagem iria junto com ele.") : "") + (dropped > 0 ? Texts.T($" {dropped} messages in line were left out.", $" {dropped} mensagens da fila foram descartadas.") : "")
                    + (_deliveries.Waiting(i.Id) is > 0 and var tasks ? Texts.T($" It still has {tasks} tasks in line, and goes on with them.", $" Ele ainda tem {tasks} tarefas na fila e segue com elas.") : "");
            }
        }
        return Texts.T($"⚠️ I tried and could not stop {i.Name}. Look at its screen.", $"⚠️ Tentei e não consegui parar {i.Name}. Veja a tela dele.");
    }

    private LiveSession? Again(LiveSession l) { lock (_lock) return (_live = _terminals.Scan()).FirstOrDefault(x => x.Pid == l.Pid && x.Started == l.Started); }

    private string SettingsFile => _store.PathOf("settings.json");
    private string SavedFile => _store.PathOf("sessions.json");
    private string OpenFile => _store.PathOf("open.json");
    public Settings Settings => _settings;

    public void Start()
    {
        LoadAgents();
        _approvals.Load();
        _agenda.EndLeftovers();
        _live = _terminals.Scan();
        _ = Task.Run(Restore);
        _ = Task.Run(Watch);
        _deliveries.Wake();
        _notices.Wake();
        FollowPanel();
    }

    // ---------------------------------------------------------------- watching

    private DateTime _fastUntil;
    /// <summary>Someone is looking: refresh quickly for a while.</summary>
    public void Look() => _fastUntil = DateTime.UtcNow.AddSeconds(10);

    private async Task Watch()
    {
        var agentsSeen = AgentsStamp();
        while (!_end.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DateTime.UtcNow < _fastUntil ? 1500 : 10_000, _end.Token);
                WakeAll();
                Refresh();
                List<Agent> agents;
                lock (_lock) agents = [.. _agents.Values];
                if (Interlocked.Exchange(ref _ticking, 1) == 0)
                    _ = Task.Run(async () =>
                    {
                        try { await _agenda.Tick(DateTime.Now); }
                        catch (Exception e) { _store.LogOnce("schedule", e); }
                        finally { Volatile.Write(ref _ticking, 0); }
                    });
                foreach (var a in agents) { a.Neglected(TimeSpan.FromMinutes(2)); a.Overdue(DateTimeOffset.Now); }
                AskAboutNew(DateTime.UtcNow);
                if (DateTime.UtcNow - _countedAt > TimeSpan.FromMinutes(1)) _ = CountSpent();
                var now = AgentsStamp();
                if (now != agentsSeen || Doubtful) { agentsSeen = now; LoadAgents(); }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { _store.Log($"watch: {e}"); }
        }
    }

    /// <summary>Reads what the agents and the terminals spent since the last time. One at a time: who asks meanwhile waits for the same.</summary>
    private Task CountSpent()
    {
        lock (_lock)
        {
            if (_counting is { IsCompleted: false }) return _counting;
            _countedAt = DateTime.UtcNow;
            var all = Spending();
            return _counting = Task.Run(() => { try { _store.Usage.Sweep(all); } catch (Exception e) { _store.LogOnce("usage", e); } });
        }
    }

    internal List<UsageSource> Spending()
    {
        lock (_lock)
        {
            UsageSource? Of(SavedSession s, LiveSession? l) => s.Host is not null || (l?.SessionId ?? s.SessionId) is not { } session ? null
                : new("terminal:" + s.Id, s.Name.Length > 0 ? s.Name : Path.GetFileName(s.Folder.TrimEnd('/', '\\')), _settings.Routes.FirstOrDefault(r => r.Agent == Deliveries.Prefix + s.Id && r.Conversation.Length > 0)?.Conversation, s.Cli, session, l?.Account ?? s.Account,
                    l?.ConfigFolder ?? (s.Cli == "codex" && s.Account is { Length: > 0 } account && CodexAccounts.Names().Contains(account) ? CodexAccounts.HomeOf(account) : null));
            return [.. _agents.Values.SelectMany(a => a.Spending()), .. _saved.Select(s => Of(s, LiveOf(s))).OfType<UsageSource>(), .. _live.Where(l => l.Remote is null).Select(l => Of(AsSaved(l), l)).OfType<UsageSource>()];
        }
    }

    /// <summary>If one of the loops that carry messages fell, what waits there does not wait for the next message. One that runs, or has nothing to do, stays as it is.</summary>
    internal void WakeAll()
    {
        List<Agent> agents;
        lock (_lock) agents = [.. _agents.Values];
        List<(string Who, Action Wake)> loops = [("deliveries", _deliveries.Wake), ("notices", _notices.Wake), .. agents.Select(a => (a.Id, (Action)a.Wake))];
        foreach (var (who, wake) in loops)
            try { wake(); }
            catch (Exception e) { _store.LogOnce($"waking {who}", e); }
    }

    private string AgentsStamp()
    {
        if (!Directory.Exists(_settings.AgentsFolder)) return "-"; // not the same as one with nothing in it
        return string.Join('|', Directory.EnumerateDirectories(_settings.AgentsFolder).Select(d => Path.Combine(d, "agent.json")).Where(File.Exists).Order().Select(f => f + File.GetLastWriteTimeUtc(f).Ticks));
    }

    private void Refresh()
    {
        var live = _terminals.Scan();
        string Look(List<LiveSession> l) => string.Join('|', l.Select(s => $"{s.Pid}{s.Name}{s.Status}"));
        bool changed;
        lock (_lock)
        {
            changed = Look(live) != Look(_live);
            _live = live;
            foreach (var s in _saved)
            {
                if (LiveOf(s) is not { } l) continue;
                if (l.SessionId is { } id && id != s.SessionId) { s.SessionId = id; changed = true; SaveSaved(); }
                if (l is { Sure: true, Blank: true } && s.SessionId is not null) { s.SessionId = null; changed = true; SaveSaved(); }
                if (s.Cli == Cli.Shell) continue;
                if (Learn(s, l) | s.Blank != (s.Blank = l.Remote is null ? l.Blank : s.Blank)) SaveSaved(); // of another computer nothing is known
            }
        }
        if (!_restoring && !_closing)
            lock (_lock)
                // A shell that ended has nothing to come back to.
                if (_saved.RemoveAll(s => s is { Cli: Cli.Shell, OpenAtStartup: false } && !Starting(s.Id) && LiveOf(s) is null && _terminals.Find(s.Id) == 0) > 0) { changed = true; SaveSaved(); }
        if (!_closing) _ = Task.Run(() => Approve(live));
        if (!_restoring && !_closing) { Remember(); _ = Task.Run(() => Survey(live)); }
        if (changed) Changed?.Invoke();
    }

    private DateTime _nextLook;
    private int _looking;

    /// <summary>
    /// The other CLIs, and a Claude Code on another computer, write nowhere here that they stopped at a question: it is seen on the screen. The moment is of when it was first seen.
    /// </summary>
    private void See(List<LiveSession> live)
    {
        if (_settings.Approvals is null || DateTime.UtcNow < _nextLook || Interlocked.Exchange(ref _looking, 1) == 1) return;
        try
        {
            foreach (var (l, status, _) in _terminals.OnScreens([.. live.Where(l => l.TrayId is not null && (l.Cli != "claude" || l.Remote is not null))]))
            {
                if (l.Seen.Length == 0) continue; // it could not be read now
                var waiting = l.Cli == "claude" ? ScreenQuestion.Read(l.Seen) is not null || ScreenChoice.Read(l.Seen) is not null : status == "waiting" || Still(l);
                if (waiting && (l.Status != "waiting" || l.StatusAt == 0)) (l.Status, l.StatusAt, l.Guessed) = ("waiting", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), true);
                else if (!waiting && l.Status == "waiting") (l.Status, l.StatusAt) = ("idle", 0);
            }
            _nextLook = DateTime.UtcNow.AddSeconds(5);
        }
        finally { Volatile.Write(ref _looking, 0); }
    }

    private readonly Dictionary<string, LiveSession> _shells = [];
    private DateTime _nextSecret;
    private List<(LiveSession, string)> _mayAsk = [];

    /// <summary>
    /// The terminals where a program may wait for a password, with what is on them. The other CLIs were just read; Claude Code and the shells are looked at less often, in one go.
    /// An empty screen: it was not read now.
    /// </summary>
    private List<(LiveSession, string)> MaySecret(List<LiveSession> live)
    {
        if (_settings.Approvals is null) return [];
        List<(LiveSession, string)> r = [.. live.Where(l => l.TrayId is not null && (l.Cli != "claude" || l.Remote is not null)).Select(l => (l, l.Seen))];
        if (DateTime.UtcNow >= _nextSecret)
        {
            _nextSecret = DateTime.UtcNow.AddSeconds(15);
            List<SavedSession> shells;
            lock (_lock) shells = [.. _saved.Where(s => s is { Cli: Cli.Shell, Host: null })];
            foreach (var id in _shells.Keys.Where(id => shells.All(s => s.Id != id) || _terminals.Find(id) == 0).ToList()) _shells.Remove(id);
            foreach (var s in shells.Where(s => !_shells.ContainsKey(s.Id) && _terminals.Find(s.Id) != 0))
                if (_terminals.InShell(s.Id) is { } pid) _shells[s.Id] = new() { Pid = pid, Cli = Cli.Shell, Folder = s.Folder, Args = [], TrayId = s.Id, Name = s.Name };
            List<LiveSession> rest = [.. live.Where(l => l is { TrayId: not null, Cli: "claude", Remote: null } && l.Status is not ("working" or "busy")), .. _shells.Values];
            var seen = rest.Count == 0 ? [] : Desktop.Current.Screens([.. rest.Select(l => (_terminals.Find(l.TrayId!), l.Pid))]);
            _mayAsk = [.. rest.Select(l => (l, seen.GetValueOrDefault(l.Pid, "")))];
            return [.. r, .. _mayAsk];
        }
        return [.. r, .. _mayAsk.Select(x => (x.Item1, ""))];
    }

    private readonly Dictionary<int, (string Screen, DateTime Since)> _still = [];

    /// <summary>A screen that is not known, and did not change for a minute: a hidden terminal would wait there without anyone knowing.</summary>
    private bool Still(LiveSession l)
    {
        if (!ScreenState.MayWait(l.Cli, l.Seen)) { _still.Remove(l.Pid); return l.Still = false; }
        if (!_still.TryGetValue(l.Pid, out var s) || s.Screen != l.Seen) _still[l.Pid] = s = (l.Seen, DateTime.UtcNow);
        return l.Still = DateTime.UtcNow - s.Since > TimeSpan.FromMinutes(1);
    }

    /// <summary>One round at a time: two would press the keys of the same question.</summary>
    private async Task Copied(List<LiveSession> live)
    {
        if (!_copying.Wait(0)) return;
        try { var copied = await Task.Run(() => _copies.Answer(live)); await _approvals.Watch([.. live.Where(l => !copied.Contains(l.Pid))]); }
        finally { _copying.Release(); }
    }

    private async Task Approve(List<LiveSession> live)
    {
        var before = _approvals.Problem;
        try { See(live); await _approvals.Fields(MaySecret(live)); await Copied(live); if (_approvals.Problem != before) Changed?.Invoke(); }
        catch (Exception e) { _store.Log($"approvals: {e}"); }
    }

    /// <summary>
    /// Keeps the list of open terminals on disk. One that disappears stays on the list for a minute: when Windows shuts down it ends the
    /// programs one by one, and the list must not shrink on the way.
    /// </summary>
    internal void Remember(DateTime? at = null)
    {
        List<LiveSession> live;
        lock (_lock) live = [.. _live];
        var busy = live.Where(InWork).ToHashSet(); // reads files, so out of the lock
        var browsers = BrowsersOf().Keys.Where(_browsers.IsOpen).Order().ToList();
        lock (_lock)
        {
            var now = at ?? DateTime.UtcNow;
            var open = live.Select(AsSaved).ToList();
            var working = live.Where(busy.Contains).Select(l => AsSaved(l).Id).ToList();
            // One that did not come back was not closed by anyone. It leaves the list when it is open again, or forgotten.
            var missing = _settings.RestoreSessions ? _open.Sessions.Where(s => _open.Missing.Contains(s.Id) && !live.Any(l => IsOpen(s, l))).ToList() : [];
            foreach (var old in _open.Sessions.Except(missing))
            {
                if (open.Any(o => Same(o, old))) { _goneSince.Remove(KeyOf(old)); continue; }
                if (!_goneSince.TryGetValue(KeyOf(old), out var since)) _goneSince[KeyOf(old)] = since = now;
                if (now - since >= TimeSpan.FromMinutes(1)) { _goneSince.Remove(KeyOf(old)); continue; }
                open.Add(old);
                if (_open.Working.Contains(old.Id)) working.Add(old.Id);
            }
            open.AddRange(missing);
            working.AddRange(missing.Select(s => s.Id).Where(_open.Working.Contains));
            var absent = missing.Select(s => s.Id).ToList();
            var boot = Desktop.Current.BootTime();
            // Compared with what was written, not with the last list: both hold the same objects, which learn the id of their conversation later.
            var print = Print(open) + "\n" + string.Join(' ', working.Order()) + "\n" + string.Join(' ', browsers) + "\n" + string.Join(' ', absent.Order());
            if (Math.Abs(_open.Boot - boot) < 120 && print == _written) { (_open.Sessions, _open.Working, _open.Missing) = (open, working, absent); return; }
            (_open, _written) = (new() { Boot = boot, Sessions = open, Working = working, Missing = absent, Browsers = browsers }, print);
            Store.Write(OpenFile, _open, FileJson.Default.OpenSnapshot);
        }
    }

    private string? _written;
    internal static string Print(IEnumerable<SavedSession> l) => string.Join('\n', l.Select(s => $"{KeyOf(s)}|{s.Name}|{s.Group}|{s.Model}|{s.Permission}|{s.Account}|{s.Host}|{s.Blank}|{string.Join('\0', s.Flags ?? [])}").Order());

    private static string KeyOf(SavedSession s) => $"{s.Id}|{s.Cli}|{s.SessionId}|{s.Folder}".ToLowerInvariant();
    private static bool Same(SavedSession a, SavedSession b) => a.Id == b.Id || a.Cli == b.Cli && a.Host == b.Host && (a.SessionId is not null && a.SessionId == b.SessionId
        || (a.SessionId is null || b.SessionId is null) && a.Folder.Equals(b.Folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether a terminal of the last boot is already back. One opened here says who it is by its id, even while its conversation is not known:
    /// it must not pass for its neighbor of the same folder.
    /// </summary>
    internal static bool IsOpen(SavedSession s, LiveSession l) => l.TrayId == s.Id || l.Cli == s.Cli && l.Remote?.Host == s.Host
        && (l.SessionId is not null && s.SessionId is not null ? l.SessionId == s.SessionId : l.TrayId is null && l.Folder.Equals(s.Folder, StringComparison.OrdinalIgnoreCase));

    private SavedSession AsSaved(LiveSession l)
    {
        if (_saved.FirstOrDefault(s => LiveOf(s) == l) is { } saved) return saved;
        if (l.Remote is { } r) return r;
        var found = new SavedSession
        {
            Id = l.TrayId ?? $"p{l.Pid}", Name = NameOf(l), Cli = l.Cli, Folder = l.Folder, SessionId = l.SessionId, Group = GroupOf(l.Folder), Account = l.Account,
            Permission = PermissionOf(l.Args), Model = l.Said.Model, Blank = l.Blank,
        };
        Learn(found, l);
        return found;
    }

    /// <summary>
    /// The options of the running program are the ones it comes back with. Not for one that an agent opened: there they were all written here, and
    /// <see cref="Cli.Exactly"/> writes them again.
    /// </summary>
    internal static bool Learn(SavedSession s, LiveSession l)
    {
        if (s.OpenedBy is not null || s.Host is not null || l.Remote is not null) return false;
        // One that came back without them does not say so any more; what was missing is still missing.
        var omitted = l.Said.Omitted.Union(s.Omitted ?? []).ToList();
        if ((s.Flags ?? []).SequenceEqual(l.Said.Keep) && omitted.Count == (s.Omitted?.Count ?? 0)) return false;
        (s.Flags, s.Omitted) = (l.Said.Keep, omitted.Count > 0 ? omitted : null);
        return true;
    }

    /// <summary>A reopened terminal keeps the freedom the person gave it, no more.</summary>
    internal static string PermissionOf(List<string> args)
    {
        args = [.. args.SelectMany(a => a.StartsWith('-') ? a.Split('=', 2) : [a])];
        if (args.Any(a => a is "--dangerously-skip-permissions" or "--dangerously-bypass-approvals-and-sandbox" or "--always-approve" or "--yolo" or "-y" or "--auto" or "danger-full-access")) return Permissions.Full;
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] is "--permission-mode" or "--approval-mode" or "--mode")
                return args[i + 1] is "bypassPermissions" or "yolo" ? Permissions.Full : args[i + 1] == "auto" ? Permissions.Auto : Permissions.Safe;
        return args.Any(a => a is "--approve-for-me" or "--full-auto") ? Permissions.Auto : Permissions.Safe;
    }

    private static string NameOf(LiveSession l) => l.Name ?? (Path.GetFileName(l.Folder) is { Length: > 0 } n ? n : l.Folder);

    private static readonly char Slash = Path.DirectorySeparatorChar;

    /// <summary>The group whose folder contains this one; the deepest wins.</summary>
    internal string GroupOf(string folder) => _settings.Groups
        // A star at the end takes the siblings too: C:\code\shop* covers the worktree C:\code\shop-fix.
        .SelectMany(g => g.Folders.Select(f => (g.Name, Folder: f.EndsWith('*') ? f[..^1] : f.TrimEnd(Slash) + Slash)))
        .Where(x => (folder.TrimEnd(Slash) + Slash).StartsWith(x.Folder, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(x => x.Folder.Length).Select(x => x.Name).FirstOrDefault() ?? "";

    private LiveSession? LiveOf(SavedSession s) => _live.FirstOrDefault(l => l.TrayId == s.Id)
        ?? (s.SessionId is null ? null : _live.FirstOrDefault(l => l.TrayId is null && l.Cli == s.Cli && l.SessionId == s.SessionId));

    // ---------------------------------------------------------------- opening at startup

    /// <summary>
    /// After a restart of the computer, brings back what was open and what is marked to open always. If only Agent Tray restarted, the terminals are
    /// still there and nothing is opened twice.
    /// </summary>
    private async Task Restore()
    {
        try
        {
            var rebooted = _open.Boot != 0 && Math.Abs(_open.Boot - Desktop.Current.BootTime()) > 120;
            var list = new List<SavedSession>();
            lock (_lock)
            {
                if (rebooted && _settings.RestoreSessions) list.AddRange(_open.Sessions);
                list.AddRange(_saved.Where(s => s.OpenAtStartup && !list.Any(o => Same(o, s))));
            }
            if (list.Count == 0) return;
            var working = list.Where(s => _open.Working.Contains(s.Id)).ToHashSet();
            foreach (var s in list.Where(s => !Store.IsId(s.Id))) s.Id = Store.NewId(); // from a terminal opened elsewhere
            var told = new List<string>();
            if (rebooted && _settings.RestoreSessions && _settings.ContinueWork)
            {
                // On disk before anything opens, so that another failure on the way does not forget anyone.
                told = [.. list.Where(s => working.Contains(s)).Select(s => s.Id)];
                if (told.Count > 0) _deliveries.Resume(told);
            }
            if (rebooted) await Prepare();
            var (opened, failed) = (new List<SavedSession>(), new Dictionary<string, string>());
            var (used, apart) = (new HashSet<string>(), new HashSet<SavedSession>());
            await Bring(list, s =>
            {
                try { lock (_lock) { _live = _terminals.Scan(); if (_live.Any(l => IsOpen(s, l))) return false; } }
                catch (Exception e) { _store.Log($"restore {s.Name}: {e.Message}"); } // what cannot be seen does not keep the others from coming back
                // Without an id, only "the last conversation of this folder" can be resumed: once per folder.
                var resume = s.SessionId is not null || s.Blank || used.Add($"{s.Cli}|{s.Folder}".ToLowerInvariant());
                // It does not stay in the list: opened by hand, it would take the conversation that the other one has open.
                if (!resume) { apart.Add(s); lock (failed) failed[s.Id] = Texts.T("Another one of the same folder has the last conversation.", "Outro da mesma pasta ficou com a última conversa."); return false; }
                if (s.Host is null) return true;
                apart.Add(s); // that one sees to itself
                lock (failed) failed[s.Id] = Texts.T("The other computer did not answer yet. It is tried for a few minutes; after that, open it by hand.", "O outro computador ainda não respondeu. Tento por alguns minutos; depois disso, abra à mão.");
                if (rebooted) lock (_lock) _open.Missing = [.. _open.Missing.Union([s.Id])]; // it is on its way: the list of what is open keeps it meanwhile
                return true;
            }, async s =>
            {
                try { await OpenTerminal(s, !_settings.RestoreHidden); opened.Add(s); }
                catch (Exception e) { _store.Log($"restore {s.Name}: {e.Message}"); lock (failed) failed[s.Id] = e.Message; }
                if (s is { Cli: "claude", Host: null, SessionId: null }) _deliveries.Leave(s.Id); // its conversation is gone: there is nothing to go on with
                await Task.Delay(1500, _end.Token); // one at a time, so as not to choke the startup
            }, s => OpenRemote(s, !_settings.RestoreHidden, rebooted, failed));
            await Stage("a look at what is open", () => { lock (_lock) _live = _terminals.Scan(); return Task.CompletedTask; });
            if (rebooted)
            {
                await Stage("another chance", () => Again(opened));
                await Stage("what did not come back", () => { NotBack([.. list.Where(s => !apart.Contains(s) && !WasClosed(s.Id) && !IsBack(s))]); return Task.CompletedTask; });
                _ = Task.Run(() => Report(list, failed, told));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _store.Log($"restore: {e}"); }
        finally { _restoring = false; Changed?.Invoke(); }
    }

    /// <summary>Right after the sign-in the network may not be there yet, and ssh gives up: it is tried for some minutes.</summary>
    private async Task OpenRemote(SavedSession s, bool visible, bool rebooted, Dictionary<string, string> failed)
    {
        try
        {
            bool kept;
            lock (_lock) kept = _saved.Any(x => x.Id == s.Id);
            var at = default(DateTime);
            bool Ours() { lock (_lock) return _launched.GetValueOrDefault(s.Id) == at && !_closed.Contains(s.Id) && (!kept || _saved.Any(x => x.Id == s.Id)); }
            if (await Insist(async () => { await OpenTerminal(s, visible); lock (_lock) at = _launched.GetValueOrDefault(s.Id); }, () => _terminals.Scan().Any(l => l.TrayId == s.Id), Ours,
                () => { if (_terminals.Find(s.Id) is var w and not 0) Desktop.Current.Close(w); }, 8, TimeSpan.FromSeconds(20), _end.Token)) return;
            _store.Log($"restore {s.Name}: {s.Host} did not answer");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e)
        {
            _store.Log($"restore {s.Name}: {e.Message}");
            lock (failed) failed[s.Id] = e.Message;
        }
        if (rebooted) await Stage(s.Name, () => { NotBack([s]); return Task.CompletedTask; });
    }

    /// <summary>Windows is ending the session: from here on nothing is forgotten.</summary>
    public void Closing() => _closing = true;
    public void KeepRunning() => _closing = false;

    private async Task OpenTerminal(SavedSession s, bool visible, bool fresh = false, bool fork = false)
    {
        if (!Store.IsId(s.Id)) s.Id = Store.NewId(); // it came from a terminal opened elsewhere
        lock (_lock)
        {
            _launched[s.Id] = DateTime.UtcNow;
            _closed.Remove(s.Id);
            if (_saved.FirstOrDefault(x => x.Id == s.Id) is { Asleep: true } awake) { awake.Asleep = false; SaveSaved(); }
        }
        await _opening.WaitAsync(_end.Token);
        try
        {
            if (s.Host is not null)
            {
                // What runs there cannot be seen, so the id of the conversation is given from here.
                var known = s.Cli == "claude";
                if (known && s.SessionId is null) { s.SessionId = Guid.NewGuid().ToString(); lock (_lock) if (_saved.Contains(s)) SaveSaved(); }
                var args = Cli.Get(s.Cli).Open(known ? null : s.SessionId, !known && !fresh && !s.Blank && s.SessionId is null, s.Model, Permissions.Clean(s.Permission));
                if (s.OpenedBy is not null) args.AddRange(Cli.Get(s.Cli).Exactly(Permissions.Clean(s.Permission)).Args);
                await _terminals.Open(s, args, visible);
            }
            else if (s.Cli == Cli.Shell)
                // What is opened inside it is of the person, and not of this terminal: it does not get its mark.
                await _terminals.Open(s, s.Run is { } first ? ["-lc", first + "; exec \"${SHELL:-/bin/sh}\" -l"] : ["-l"], visible, new() { ["AGENT_TRAY_ID"] = "" });
            else
            {
                if (s is { Blank: true, SessionId: null }) fresh = true;
                if (s.Cli == "claude" && !fresh && !Recent.Exists(s.Folder, s.SessionId)) (fresh, fork, s.SessionId) = (true, false, null);
                var (exe, left) = (Cli.Get(s.Cli).Find() ?? "", new List<string>());
                var args = Flags.Open(Cli.Get(s.Cli), s.OpenedBy is null ? s.Flags : null, s.SessionId, !fresh && s.SessionId is null, s.Model, Permissions.Clean(s.Permission), fork, a => Desktop.Current.Fits(exe, a), left);
                if (left.Count > 0) lock (_lock) { s.Omitted = [.. (s.Omitted ?? []).Union(left)]; if (_saved.Contains(s)) SaveSaved(); }
                if (s.Omitted is { Count: > 0 } missing) _store.Log($"terminal {s.Id} opens without {string.Join(", ", missing)}: a secret, an option that is not known, or one that cannot be written here");
                if (fresh && s.Cli == "claude" && s.Name.Length > 0 && s.Name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')) args.AddRange(["--name", s.Name]);
                if (s.Cli == "claude" && _settings.WrittenQuestions) args.AddRange(InWriting.Arguments(args, LastSpoke.Settings(_store, Path.Combine(AppContext.BaseDirectory, "atray" + (OperatingSystem.IsWindows() ? ".exe" : "")))));
                Dictionary<string, string> environment = [];
                if (s.OpenedBy is not null) { (var exactly, environment) = Cli.Get(s.Cli).Exactly(Permissions.Clean(s.Permission)); args.AddRange(exactly); }
                await _terminals.Open(s, args, visible, environment);
            }
        }
        finally { _opening.Release(); }
        Look();
        if (Trusts(_settings, s, AtHome(s))) _ = Task.Run(() => Trust(s.Id, s.Cli));
        if (HomeOf(s) is { } own) _ = Task.Run(() => Import(s.Id, own));
        if (s is { Cli: "codex", Host: null, SessionId: not null }) _ = Task.Run(() => Retry(s.Id));
    }

    /// <summary>The service of Codex holds a conversation for a while after its window closed, and the screen would wait for a key forever.</summary>
    private async Task Retry(string id)
    {
        try
        {
            for (var (i, tries) = (0, 0); i < 240; i++)
            {
                await Task.Delay(5000, _end.Token);
                if (_terminals.Scan().FirstOrDefault(l => l.TrayId == id) is not { } live) { if (i > 5) return; continue; }
                if (_terminals.OnScreen(live).Status is "idle" or "working") { if (tries > 0) _store.Log($"terminal {id}: Codex gave the conversation back after {tries} tries"); return; }
                if (Desktop.Current.Retry(_terminals.Find(id), live.Pid)) tries++;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _store.Log($"retry: {e.Message}"); }
    }

    /// <summary>What a new terminal may do: what was asked, or else what the owner chose for all, up to what who opens it has.</summary>
    internal static string Born(Settings settings, string asked, string? most) => asked.Length > 0 ? Permissions.Clean(asked)
        : most is not null && Permissions.Rank(most) < Permissions.Rank(settings.TerminalPermission) ? Permissions.Clean(most) : Permissions.Clean(settings.TerminalPermission);

    /// <summary>The person said yes to the folders that they open. One that an agent chose may have settings and hooks that nobody looked at, so that question waits for the owner.</summary>
    /// <param name="home">An agent opened it in the folder where that agent itself already runs without limits.</param>
    internal static bool Trusts(Settings settings, SavedSession s, bool home = false) => settings.TrustFolders && s is { Cli: "claude" or "agy" or "grok", Host: null } && (s.OpenedBy is null || home);

    private bool AtHome(SavedSession s)
    {
        if (s.OpenedBy is not { } by || !by.StartsWith("agent:")) return false;
        lock (_lock) return _agents.GetValueOrDefault(by["agent:".Length..]) is { Config.Permission: Permissions.Full } a && OwnImports.Home(a.Folder, s.Folder);
    }

    /// <summary>The question about the folder comes a few seconds after the program starts, and only where it was never answered.</summary>
    private async Task Trust(string id, string cli)
    {
        try
        {
            var past = 0;
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(2000, _end.Token);
                if (_terminals.Scan().FirstOrDefault(l => l.TrayId == id) is not { } live) continue;
                if (live.Ready) return;
                var window = _terminals.Find(id);
                // The others do not say on the disk that they began. After that, the same words on the screen would be only a text.
                if (cli != "claude")
                {
                    past = ScreenState.Read(cli, Desktop.Current.Screen(window, live.Pid)) is "idle" or "working" ? past + 1 : 0;
                    if (past == 3) return;
                    if (past > 0) continue;
                }
                if (!Desktop.Current.Trust(window, live.Pid)) continue;
                _store.Log($"trusted {live.Folder}");
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _store.Log($"trust: {e.Message}"); }
    }

    /// <summary>The folder of the agent that opened this terminal, when the terminal is inside it.</summary>
    private string? HomeOf(SavedSession s)
    {
        if (s is not { Cli: "claude", Host: null, OpenedBy: { } by } || !by.StartsWith("agent:")) return null;
        lock (_lock) return _agents.GetValueOrDefault(by["agent:".Length..]) is { } a && OwnImports.Plain(a.Folder, s.Folder) ? a.Folder : null;
    }

    /// <summary>The rules of an agent, in a folder of its own, need no answer of the owner. It may come long after the window, when another question was there first.</summary>
    private async Task Import(string id, string own)
    {
        try
        {
            for (var i = 0; ; i++)
            {
                await Task.Delay(i < 30 ? 2000 : 10_000, _end.Token);
                if (_terminals.Scan().FirstOrDefault(l => l.TrayId == id) is not { } live) { if (i > 5) return; continue; }
                if (live.Ready) return;
                var window = _terminals.Find(id);
                if (ScreenChoice.Read(Desktop.Current.Screen(window, live.Pid)) is not { } c || OwnImports.Option(c, own, live.Folder) is not { } yes) continue;
                if (!Desktop.Current.Choose(window, live.Pid, c.Print, yes)) continue;
                _store.Log($"terminal {id}: imported the rules of its own agent");
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _store.Log($"import: {e.Message}"); }
    }

    // ---------------------------------------------------------------- agents

    /// <summary>Agents that are not in their folder now, since when, and in how many looks.</summary>
    private readonly Dictionary<string, (DateTime Since, int Looks)> _absent = [];
    /// <summary>Agents that left with all the others, or with the folder: each one comes back with its queue if its folder does.</summary>
    private readonly Dictionary<string, Agent> _parted = [];
    private bool Doubtful { get { lock (_lock) return _absent.Count > 0; } }

    /// <summary>
    /// An agent that is not there may be on a disk that is not connected, or be in the middle of a copy. It is only taken for removed when the folder of the agents
    /// can be read and it was missing for a minute, in several looks. Until then it does nothing, and its queue waits.
    /// </summary>
    private bool Left(string id, Agent a, bool there, DateTime now)
    {
        if (Moved(a)) return true; // the person chose another folder
        if (!there) { _absent.Remove(id); return false; }
        var (since, looks) = _absent.GetValueOrDefault(id, (now, 0));
        _absent[id] = (since, looks + 1);
        return looks >= 2 && now - since >= TimeSpan.FromMinutes(1);
    }

    private bool Moved(Agent a) => !Path.TrimEndingDirectorySeparator(Path.GetFullPath(_settings.AgentsFolder)).Equals(Path.GetDirectoryName(Path.GetFullPath(a.Folder)), StringComparison.OrdinalIgnoreCase);

    /// <summary>The agents that work without a yes of the owner: the ones that were there when this began to be asked, or in the folder when the owner chose it.</summary>
    private HashSet<string>? _known;
    private bool _chosen;
    private string KnownFile => _store.PathOf("known-agents.json");

    /// <summary>Under the lock.</summary>
    private void Recognize(bool there)
    {
        if (_known is null && File.Exists(KnownFile))
            try { _known = [.. Store.Read(KnownFile, FileJson.Default.KnownAgents).Ids]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _store.LogOnce("known agents", e); return; } // what each one was granted is kept apart
        if (_known is not null && !(_chosen && there)) return;
        // Who had an agent before the update, and whose folder is not here yet, is known by what is kept of it.
        var data = _store.PathOf("agents");
        var had = _known is null && Directory.Exists(data) ? Directory.EnumerateDirectories(data).Select(d => Path.GetFileName(d)!.ToLowerInvariant()).ToList() : [];
        var here = there ? Directory.EnumerateDirectories(_settings.AgentsFolder).Where(d => File.Exists(Path.Combine(d, "agent.json"))).Select(d => Path.GetFileName(d)!.ToLowerInvariant()).ToList() : [];
        if (_known is null && !there && had.Count > 0) return; // the disk where they are may still come
        _known = [.. _known ?? [], .. had, .. here];
        _chosen = false;
        try { Store.Write(KnownFile, new() { Ids = [.. _known.Order()] }, FileJson.Default.KnownAgents); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _store.LogOnce("known agents", e); }
    }

    private sealed class Newcomer { public string Seal = ""; public DateTime Next; public int Times; public CancellationTokenSource? End; }
    private readonly Dictionary<string, Newcomer> _new = [];
    /// <summary>How long its file stays the same before the owner is asked: somebody may still be writing it.</summary>
    internal TimeSpan Settled { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Asks the owner about each agent whose folder was made by hand. Called every few seconds.</summary>
    internal void AskAboutNew(DateTime now)
    {
        lock (_lock)
        {
            foreach (var (id, n) in _new.ToList())
                if (_agents.GetValueOrDefault(id) is not { Waits: true, Denied: false }) { n.End?.Cancel(); _new.Remove(id); } // decided on the computer, or gone
            foreach (var a in _agents.Values.Where(a => a is { Waits: true, Denied: false, Problem: null, Asked.Enabled: true }))
            {
                if (!_new.TryGetValue(a.Id, out var n)) _new[a.Id] = n = new() { Seal = a.Seal, Next = now + Settled };
                if (n.Seal != a.Seal) { n.End?.Cancel(); (n.Seal, n.Next) = (a.Seal, now + Settled); }
                // A few at a time, and not for ever: its card in the window goes on saying it.
                if (n.End is not null || now < n.Next || n.Times >= 5 || a.Approve is null || _new.Values.Count(x => x.End is not null) >= 5) continue;
                n.Times++;
                n.End = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
                var (its, shown, what) = (n.End, Grants.Clone(a.Asked), a.Introduction);
                _ = Task.Run(() => AskAbout(a, n, its, shown, what));
            }
        }
    }

    private async Task AskAbout(Agent a, Newcomer n, CancellationTokenSource end, AgentConfig shown, string what)
    {
        try
        {
            var no = await _approvals.Ask(Approvals.Signature, what, end.Token, patience: TimeSpan.FromDays(1));
            lock (_lock)
            {
                if (end.IsCancellationRequested || _agents.GetValueOrDefault(a.Id) != a) return;
                if (no is null) a.Answered(shown);
                else if (no == Approvals.SaidNo) a.Answered(null);
                else if (no == Approvals.Unreached) { n.Times--; n.Next = DateTime.UtcNow.AddMinutes(5); } // nobody saw it
                else if (no != Approvals.Late) n.Times = int.MaxValue; // it cannot be shown there: the message says so
            }
            LoadAgents();
        }
        catch (Exception e) { _store.LogOnce($"asking about {a.Id}", e); }
        finally { lock (_lock) { n.End = null; end.Dispose(); } }
    }

    /// <summary>One that waits for the owner is not opened, asked nor scheduled by anybody.</summary>
    private Agent Working(string id) => AgentOf(id) is { Waits: true } a ? throw new InvalidOperationException(a.Wants) : AgentOf(id);

    internal void LoadAgents(DateTime? at = null)
    {
        lock (_lock)
        {
            var found = new Dictionary<string, Agent>();
            var there = Directory.Exists(_settings.AgentsFolder);
            Recognize(there);
            if (there)
                foreach (var d in Directory.EnumerateDirectories(_settings.AgentsFolder).Where(d => File.Exists(Path.Combine(d, "agent.json"))))
                {
                    var id = Path.GetFileName(d).ToLowerInvariant();
                    if ((_agents.TryGetValue(id, out var a) || _parted.TryGetValue(id, out a)) && a.Folder == d) { a.HoldsGroup = Walled; a.Reload(); } else (a = new Agent(_store, d, _known?.Contains(id) != true, Walled)).EndLeftovers();
                    if (_parted.Remove(id)) a.Back();
                    _absent.Remove(id);
                    found[id] = a;
                }
            var alone = found.Count == 0;
            foreach (var (id, a) in _agents.Where(x => !found.ContainsKey(x.Key)).ToList())
            {
                if (!Left(id, a, there, at ?? DateTime.UtcNow)) { a.Reload(); found[id] = a; continue; } // it says there that its settings cannot be read
                if (alone || Moved(a))
                {
                    // All of them at once is what a disk that went away looks like: what waits stays on disk.
                    a.Neglected(TimeSpan.Zero);
                    a.Quit();
                    _parted[id] = a;
                }
                else a.Stop();
                _absent.Remove(id);
                _store.Log($"agent {id}: its folder is gone{(alone || Moved(a) ? ", and its queue is kept" : "")}");
            }
            _agents = found;
            foreach (var (id, box) in _inboxes.ToList())
                if (!found.TryGetValue(id, out var a) || !Listens(a) || box.Key != Inbox.KeyOf(a, _settings.CourierFolder)) { box.Dispose(); _inboxes.Remove(id); }
            var courier = new Courier(_settings.CourierFolder, _store);
            var accounts = courier.Installed ? _settings.Routes.Where(r => r.Agent.Length > 0).Select(r => r.Account).ToHashSet() : [];
            if (courier.Installed && _settings.Approvals is { } approvals) accounts.Add(approvals.Account);
            foreach (var (account, router) in _routers.ToList())
                if (!accounts.Contains(account) || !router.Key.StartsWith(courier.Folder + "|")) { router.Dispose(); _routers.Remove(account); }
            foreach (var account in accounts.Where(x => !_routers.ContainsKey(x)))
                (_routers[account] = new Router(account, courier, _store, () => { lock (_lock) return [.. _settings.Routes]; }, id => { lock (_lock) return _agents.GetValueOrDefault(id); }, TerminalOf,
                    (id, m) => { if (_deliveries.Add(id, m)) Changed?.Invoke(); })
                {
                    Approval = Decides, Warn = (m, text, why) => _notices.Add(m.Message.Id, $"{m.Account}/{m.Conversation}", text, why), Before = _said.Before,
                    Own = talk => { lock (_lock) return _agents.Values.Where(a => a.Config.Inbox is { Project.Length: > 0 } box && box.Conversation == talk).OrderByDescending(a => a.Config.Enabled).FirstOrDefault(); },
                }).Start();
            foreach (var a in found.Values)
            {
                a.Resembles(Namesake(a.Config.Name, a));
                // With the id, which is of nobody else, when the name is not enough.
                a.Approve = _settings.Approvals is null || !courier.Installed ? null : (what, from, end) => _approvals.Ask(a.Alike is null ? a.Config.Name : $"{Agent.Short(a.Config.Name, 35)} ({a.Id})", what, end, from);
                a.ReceivedAfter = () => TimeSpan.FromSeconds(_settings.ReceivedAfter);
                a.Mark = _marks.Put;
                a.Pending = _deliveries.Pending;
                (a.Concluded, a.Cost) = (_agenda.Ended, _agenda.Spend);
                a.Tell = text => _ = Task.Run(async () => { try { await Inform(text); } catch (Exception e) { _store.LogOnce("telling the owner", e); } });
                a.Warn = (m, text) => { if (m.To is not null) a.Tell($"{a.Config.Name}: {text}"); else if (!m.Guest) _notices.Add(m.Id, m.From, text, anyway: true); };
                a.DefaultModel = cli => _settings.Models.GetValueOrDefault(cli);
                a.Reply = (m, text, voice) => m.To is { } there ? courier.Say(a.Config.Name, a.Id, there, null, text, false, () => m.Held = true) : m.From.Length > 0 ? courier.Say(a.Config.Name, a.Id, null, m.Answers ?? m.Id, text, voice, () => m.Held = true)
                    : a.Config.Inbox is { } box ? courier.Say(a.Config.Name, box.Project, null, m.Answers ?? m.Id, text, voice, () => m.Held = true) : Task.FromResult(false);
                if (Listens(a) && !_inboxes.ContainsKey(a.Id)) (_inboxes[a.Id] = new Inbox(a, courier, _store)
                {
                    Approval = Decides,
                    // When the conversation has a route, that one takes care of it.
                    Warn = (m, text, why) => { lock (_lock) if (_settings.Routes.Any(r => r.Conversation == m.Conversation && _routers.ContainsKey(r.Account))) return; _notices.Add(m.Message.Id, $"{m.Account}/{m.Conversation}", text, why); },
                }).Start();
                a.Wake(); // what was in the queue when the computer went off
            }
        }
        Changed?.Invoke();
    }

    private SavedSession? TerminalOf(string route)
    {
        if (!route.StartsWith(Deliveries.Prefix)) return null;
        lock (_lock) return _saved.FirstOrDefault(s => s.Id == route[Deliveries.Prefix.Length..]);
    }

    private bool Listens(Agent a) => a.Config.Enabled && a.Problem is null && a.Config.Inbox is { Conversation.Length: > 0, Project.Length: > 0 }
        && new Courier(_settings.CourierFolder, _store).Installed;

    // ---------------------------------------------------------------- view

    public StateView View()
    {
        lock (_lock)
        {
            var items = new List<ItemView>();
            foreach (var a in _agents.Values.OrderBy(a => a.Config.Name))
            {
                var box = _inboxes.GetValueOrDefault(a.Id);
                items.Add(new()
                {
                    Id = a.Id, Kind = "agent", Name = a.Config.Name, Group = Known(a.Config.Group), Cli = a.Config.Cli, Folder = a.Folder, Model = a.Config.Model,
                    Status = a.Problem is not null || box?.Problem is not null ? "error" : !a.Config.Enabled ? "off" : a.Working ? "working" : "idle",
                    Detail = a.Problem ?? box?.Problem ?? a.Warning ?? (a.Working ? a.Doing : a.Alike ?? a.Config.Description), Saved = true, Managed = true, Queued = a.Queued,
                    Since = a.Since, Used = a.Used, Why = _shown.Contains(a.Id) ? Texts.T("its browser is open", "o navegador dele está aberto") : null, HasBrowser = a.Config.Browser is { Enabled: true }, HasInbox = box is not null || _settings.Routes.Any(r => r.Agent == a.Id && _routers.ContainsKey(r.Account)), Visible = _terminals.Find(TerminalId(a)) is var w and not 0 && Desktop.Current.IsWindowVisible(w),
                });
            }
            var shown = new HashSet<LiveSession>();
            foreach (var s in _saved)
            {
                var l = LiveOf(s);
                if (l is not null) shown.Add(l);
                items.Add(Row(s, l, true));
            }
            foreach (var l in _live.Where(l => !shown.Contains(l) && !_agents.Values.Any(a => TerminalId(a) == l.TrayId))) items.Add(Row(AsSaved(l), l, false));
            return new()
            {
                Items = items, Browsers = _left, Settings = _settings, Accounts = Accounts.Names(), CodexAccounts = CodexAccounts.Names(), Hosts = Remote.Hosts(), Clis = Cli.All.Where(c => c.Find() is not null).Select(c => c.Id).ToList(),
                StartsWithWindows = Desktop.Current.StartsWithComputer, InboxProblem = _inboxes.Values.Concat<Listener>(_routers.Values).Select(b => b.Problem).Append(_approvals.Problem).Prepend(Desktop.Current.Problem).FirstOrDefault(p => p is not null) ?? "",
            };
        }
    }

    private string Known(string group) => _settings.Groups.FirstOrDefault(g => g.Name.Equals(group, StringComparison.OrdinalIgnoreCase))?.Name ?? "";

    private ItemView Row(SavedSession s, LiveSession? l, bool saved)
    {
        var w = _terminals.Find(l?.TrayId ?? s.Id);
        var shown = w != 0 || l is null ? w : _terminals.HostOf(l.Pid);
        return new()
        {
            Id = s.Id, Name = s.Name.Length > 0 ? s.Name : l is null ? s.Folder : NameOf(l), Cli = s.Cli, Folder = s.Folder, Model = s.Model, Account = s.Account, Host = s.Host,
            Group = Known(s.Group) is { Length: > 0 } g ? g : GroupOf(s.Folder), Status = l?.Status ?? (w != 0 && (Starting(s.Id) || s is { Cli: Cli.Shell }) ? "idle" : s.Asleep ? "asleep" : "closed"), Hibernates = s.Hibernates, Flags = s.Flags, Omitted = s.Omitted, Saved = saved, OpenedBy = s.OpenedBy is { } by ? NameBy(by) : null, Task = _deliveries.Tasks().GetValueOrDefault(s.Id)?.State, OpenAtStartup = s.OpenAtStartup, Queued = _deliveries.Waiting(s.Id), HasInbox = saved && _settings.Routes.Any(r => r.Agent == Deliveries.Prefix + s.Id && _routers.ContainsKey(r.Account)),
            Managed = w != 0, CanHide = shown != 0, Visible = shown != 0 ? Desktop.Current.IsWindowVisible(shown) : l is not null, Since = l is { StatusAt: > 0 } ? DateTimeOffset.FromUnixTimeMilliseconds(l.StatusAt) : null, MemoryMb = l is null || s.Host is not null ? 0 : Memory(l.Pid),
            Why = l is null ? null : !saved ? Texts.T("opened outside of Agent Tray", "aberto por fora do Agent Tray") : !s.Hibernates || s.Host is not null || !Hibernate.Contains(s.Cli) ? Texts.T("set to stay open", "marcado para ficar aberto") : _hibernation.Said(s.Id),
        };
    }

    /// <summary>It was opened moments ago and its program may not have shown up yet.</summary>
    private bool Starting(string id) { lock (_lock) return _launched.TryGetValue(id, out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(15); }

    private static int Memory(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return (int)(p.WorkingSet64 >> 20); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return 0; }
    }

    private static string TerminalId(Agent a) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a.Id)))[..6];

    // ---------------------------------------------------------------- commands

    /// <summary>For the tests, that have no web panel.</summary>
    internal int? AsPanel { get; init; }
    private int PanelPid => AsPanel ?? _panel.Pid;

    public async Task<Response> Handle(Request r, int caller = 0)
    {
        try
        {
            var by = CallerOf(r, caller);
            r.Owner = r.Command is "accounts" or "web-code" or "web-start" && by is null && IsOwner(r, caller);
            if (by is not null) Wall(by, r); // first: what it may not see is not there, whatever permission it has
            if (by is not null && !Free(r.Command)) Allow(by, r);
            var response = await Do(r, by);
            if (by is not null) response = Shown(by, r, response);
            if (r.Command is not ("state" or "agent" or "recent" or "conversations" or "models" or "quotas" or "stats" or "scheduled" or "task" or "peek" or "message" or "web" or "accounts" or "web-check" or "web-code" or "courier" or "reach")) Changed?.Invoke();
            return response;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new() { Ok = false, Error = e.Message };
        }
    }

    private async Task<Response> Do(Request r, Caller? by)
    {
        if (r.Command is "web" || r.Command.StartsWith("web-")) return await Web(r);
        if (r.Command is "courier" || r.Command.StartsWith("courier-")) return await CourierControl(r);
        switch (r.Command)
        {
            case "state": Look(); return new() { State = View() };
            case "show": Reveal(r.Id!); await Show(r.Id!); return new();
            case "view": return await See(r.Id!);
            case "hide": HideTerminal(r.Id!); return new();
            case "hide-all": HideAll(); return new();
            case "close": Reveal(r.Id!); return new() { Text = await Close(r.Id!, by?.Who ?? "") };
            case "open":
            {
                var s = r.Session ?? throw new ArgumentException("session");
                _ = Cli.Get(s.Cli = CliFor(s.Cli, by));
                s.Permission = Born(_settings, s.Permission, by?.Permission);
                s.Id = Store.NewId();
                lock (_lock) s.Line = by?.All.SelectMany(c => Line(c.Who)).Where(w => w != by.Who).Distinct().ToList() is { Count: > 0 } line ? line : null;
                (s.OpenedBy, s.Asleep, s.Flags, s.Omitted, s.Blank) = (by?.Who, false, null, null, by is not null && Walled && s.SessionId is null); // with groups apart, the last conversation of a folder may be of others
                s.Run = null;
                if (s.Cli == Cli.Shell) Plain(s, by);
                if (by is not null)
                {
                    if (s.Group.Length == 0) s.Group = by.Group;
                    if (s.Host is { Length: > 0 } && s.Cli == "opencode" && s.Permission != Permissions.Full) throw new ArgumentException("opencode on another computer cannot be told what to ask for.");
                    _ = Cli.Get(s.Cli).Exactly(Permissions.Clean(s.Permission)); // refused before anything opens
                    lock (_lock) if (_saved.Count(x => x.OpenedBy == by.Who && LiveOf(x) is not null) >= MostOpen) throw new InvalidOperationException($"You already have {MostOpen} terminals open. Close one with: atray close <id>");
                }
                (s.Account, s.Host) = (string.IsNullOrWhiteSpace(s.Account) ? null : s.Account.Trim(), string.IsNullOrWhiteSpace(s.Host) ? null : s.Host.Trim());
                if (s.Host is not null && !Remote.Valid(s.Host)) throw new ArgumentException($"This computer name is not valid: {s.Host}");
                if (s.Account is not null && !Accounts.Fits(s.Cli, s.Account, s.Host)) throw new ArgumentException($"This account cannot be used here: {s.Account}");
                s.Folder = s.Host is null ? Path.GetFullPath(s.Folder) : s.Folder.Trim().TrimEnd('/') is { Length: > 0 } there ? there : "~";
                s.Permission = Permissions.Clean(s.Permission);
                if (s is { Host: null, SessionId: null }) s.Model ??= _settings.Models.GetValueOrDefault(s.Cli);
                if (s.Name.Length == 0) s.Name = s.Host is null || s.Folder != "~" ? Path.GetFileName(s.Folder) : s.Host;
                // Saved first: a terminal that takes long to open is not lost.
                lock (_lock) { _saved.Add(s); SaveSaved(); }
                lock (_lock) _launched[s.Id] = DateTime.UtcNow;
                try { await OpenTerminal(s, !r.Flag, fresh: s.SessionId is null); }
                catch { lock (_lock) { _saved.Remove(s); SaveSaved(); } throw; }
                return new() { Id = s.Id };
            }
            case "save":
                lock (_lock)
                {
                    var n = r.Session ?? throw new ArgumentException("session");
                    if (_saved.FirstOrDefault(s => s.Id == r.Id) is { } known) (known.Name, known.Group, known.OpenAtStartup, known.Hibernates, known.Model, known.Permission) = (n.Name, n.Group, n.OpenAtStartup, n.Hibernates, n.Model, n.Permission.Length == 0 ? known.Permission : Permissions.Clean(n.Permission));
                    else
                    {
                        // A terminal opened elsewhere: from now on it is ours, under the id its window has, if it has one.
                        var live = _live.FirstOrDefault(l => (l.TrayId ?? $"p{l.Pid}") == r.Id) ?? throw new ArgumentException("This session has already ended.");
                        var s = AsSaved(live);
                        (s.Id, s.Name, s.Group, s.OpenAtStartup, s.Hibernates) = (live.TrayId ?? Store.NewId(), n.Name, n.Group, n.OpenAtStartup, n.Hibernates);
                        _saved.Add(s);
                    }
                    SaveSaved();
                }
                return new();
            case "forget":
                AllowForget(by, Deliveries.Prefix + r.Id);
                lock (_lock)
                {
                    if (_settings.Routes.Any(x => x.Agent == Deliveries.Prefix + r.Id)) throw new ArgumentException("It answers a conversation. Take that away first.");
                    _saved.RemoveAll(s => s.Id == r.Id);
                    if (_open.Missing.Remove(r.Id!)) _open.Sessions.RemoveAll(s => s.Id == r.Id);
                    SaveSaved();
                }
                _deliveries.Forget(r.Id!);
                _agenda.Forget(Deliveries.Prefix + r.Id);
                return new();
            case "send":
            {
                var (s, l) = Target(r.Id!);
                if (Untaken(s) is { } untaken) throw new ArgumentException(untaken);
                if (by?.Who == "terminal:" + s.Id) throw new ArgumentException("This is the terminal where you are.");
                if (l is null && s.Id != r.Id) throw new ArgumentException("This session has already ended.");
                // Its name says what it did before, when this is another task.
                var again = by is not null && _deliveries.Task(s.Id, "", false) is not null;
                return new() { Id = _deliveries.Give(r.Id!, r.Text ?? "", by?.Who ?? "", by?.Name ?? "", by?.About), Text = again ? $"It is called \"{Agent.Short(s.Name, 60)}\". If this is another task, give it the name of this one: atray edit {s.Id} --name \"...\"" : null };
            }
            case "task":
            {
                if (_deliveries.Task(r.Id!, by?.Who ?? "", r.Flag) is { } t) return new() { Task = t };
                var (s, l) = Target(r.Id!);
                if (r.Flag) throw new ArgumentException("Nothing was sent to this terminal.");
                return new() { Task = new() { Terminal = r.Id!, State = "done", Answer = _answers.Last(s.Cli, l?.SessionId ?? s.SessionId, null, l?.ConfigFolder) ?? throw new ArgumentException("What it said last could not be read. See its screen with: atray peek " + r.Id) } };
            }
            case "question":
            {
                if (by is null || !by.Who.StartsWith("terminal:")) throw new ArgumentException(by is null ? "This is for a terminal of Agent Tray to ask the owner." : "An agent asks in its own answer: write the question there.");
                return new() { Text = await _inWriting.Ask(by.Who[9..], by.Name, r.Text ?? "") };
            }
            case "peek":
            {
                var (its, seen) = Target(r.Id!);
                if (its is { Cli: Cli.Shell, Host: null } && WindowOf(r.Id!) is var shell and not 0) return new() { Screen = Desktop.Current.Screen(shell, 0) };
                var l = seen ?? throw new ArgumentException("This terminal is not open.");
                if (l.Remote is null && l.Cli != "claude") _terminals.WithStatus(l);
                return new() { Screen = Desktop.Current.Screen(_terminals.Find(l.TrayId ?? ""), l.Pid) is { Length: > 0 } text ? text : throw new InvalidOperationException("Its screen cannot be read here. See it with: atray show " + r.Id) };
            }
            case "messages": return new() { Steps = _store.Trail.Last(r.Text, r.Flag ? 1000 : 20, Watchable(by)) };
            case "message": return new() { Text = _deliveries.Text(r.Id ?? "") };
            case "reply": return new() { Text = await _deliveries.Reply(r.Id!, r.Text ?? "") };
            case "reach": return new() { Reach = Reached(by, (r.Text ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)) };
            case "models":
            {
                var cli = Cli.Get(r.Id!);
                lock (_lock) if (_models.TryGetValue(cli.Id, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(10)) return new() { Models = known.List };
                var list = cli.Find() is null ? [] : await cli.Models();
                lock (_lock) if (list.Count > 0) _models[cli.Id] = (DateTime.UtcNow, list);
                return new() { Models = list };
            }
            case "quotas":
            {
                Task<List<QuotaView>> reading;
                lock (_lock)
                {
                    // Who asks at the same time waits for the same answer.
                    if (_quotas is null || _quotas.IsFaulted || _quotas.IsCompleted && (r.Flag || DateTime.UtcNow - _quotasAt > TimeSpan.FromMinutes(1))) (_quotas, _quotasAt) = (Task.Run(Quotas.Read), DateTime.UtcNow);
                    reading = _quotas;
                }
                return new() { Quotas = await reading };
            }
            case "stats":
            {
                var reading = CountSpent();
                // The first time there may be years to read.
                await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(10)));
                return new() { Usage = await Task.Run(() => _store.Usage.Of(Usage.By(r.Text), Usage.Since(r.Id), Watchable(by))), Text = reading.IsCompleted ? null : "Still reading what there is from before: there will be more in a moment." };
            }
            case "ask":
                if (string.IsNullOrWhiteSpace(r.Text)) throw new ArgumentException("The request is empty.");
                Working(r.Id!).Ask(new() { Id = Guid.NewGuid().ToString("N"), Text = by is null ? r.Text : Asked(by, r.Text), By = by is null ? null : $"{by.Name} ({KindOf(by)})", At = DateTimeOffset.Now });
                return new();
            case "scheduled":
            {
                // What others have to do is not for an agent to read.
                var all = by is null || by.Permission == Permissions.Full ? _agenda.Items : [.. _agenda.Items.Where(t => t.By == MakerId(by) || Itself(by, t.Agent))];
                return new() { Scheduled = all, Text = _agenda.Listed(all) };
            }
            case "routine":
            {
                var on = r.Flag;
                if (_agenda.Get(r.Id ?? "") is { Off: { } off } it && on && by is not null && off != MakerId(by) && (off == "owner" || by.Permission != Permissions.Full)) throw new UnauthorizedAccessException("Only the owner turns this one on again.");
                _agenda.Switch(r.Id ?? "", on, by is null ? "owner" : MakerId(by), DateTime.Now);
                return new();
            }
            case "schedule": return new() { Id = await Schedule(r.Schedule ?? throw new ArgumentException("schedule"), r.Text ?? "daily", by) };
            case "unschedule": _agenda.Remove(r.Id!); return new();
            case "stop":
                lock (_lock) if (_agents.TryGetValue(r.Id!, out var one)) { one.Stop(); return new(); }
                return new() { Text = await StopNow(View().Items.FirstOrDefault(i => i.Kind == "terminal" && i.Id == Target(r.Id!).Session.Id) ?? throw new ArgumentException($"There is no terminal {r.Id}. See: atray list"), "") };
            case "new-conversation": AgentOf(r.Id!).NewConversation(); return new();
            case "agent": Look(); var a = AgentOf(r.Id!); return new() { Agent = a.Asked, Activity = a.Activity, Id = a.Folder, Text = a.AllWanted };
            case "create-agent":
            {
                var c = Checked(r.Agent);
                var id = Store.Slug(c.Name);
                Free(c.Name, null);
                if (r.Text is { Length: > 0 } group)
                {
                    if (File.Exists(Path.Combine(_settings.AgentsFolder, id, "agent.json"))) throw new InvalidOperationException("There is already an agent with this name.");
                    await new Courier(_settings.CourierFolder, _store).CreateGroup(id, id, group);
                    c.Inbox = new() { Conversation = id, Project = id };
                }
                string made;
                lock (_lock)
                {
                    Recognize(Directory.Exists(_settings.AgentsFolder));
                    made = Path.GetFileName(Agent.Create(_settings.AgentsFolder, c)).ToLowerInvariant();
                    var before = _known?.Contains(made) == true;
                    (_known ??= []).Add(made); // made here: nobody has to ask about it
                    try { LoadAgents(); } finally { if (!before) _known.Remove(made); }
                }
                Inherit(by, made);
                lock (_lock)
                    if (_agents.GetValueOrDefault(made) is { Wants: not null } again) // one with this name was here before, with less
                        if (NotTheirs(by, again, c).Count == 0) again.Give(c); else return new() { Id = made, Text = again.AllWanted };
                return new() { Id = made };
            }
            case "conversations":
            {
                var list = await new Courier(_settings.CourierFolder, _store).Conversations();
                lock (_lock)
                    foreach (var c in list)
                        if (_settings.Routes.FirstOrDefault(x => x.Account == c.Account && x.Conversation == c.Alias) is { } route) (c.Agent, c.Permission) = (route.Agent, route.Permission);
                        else if (c.Alias.Length > 0 && _agents.Values.FirstOrDefault(x => x.Config.Inbox?.Conversation == c.Alias) is { } own) (c.Agent, c.Own) = (own.Id, true);
                return new() { Conversations = list };
            }
            case "route":
            {
                var n = r.Route ?? throw new ArgumentException("route");
                if (n.Account.Length == 0) throw new ArgumentException("Which account?");
                if (n.Agent.Length > 0)
                {
                    if (n.Agent.StartsWith(Deliveries.Prefix))
                    {
                        var t = TerminalOf(n.Agent) ?? throw new ArgumentException("There is no terminal with this id. One opened elsewhere has to be kept in Agent Tray first.");
                        if (t.Cli != "claude" || t.Host is not null) throw new ArgumentException("Only a Claude Code terminal of this computer can receive messages: the others do not say when they are free. Use an agent.");
                        if (n.Conversation.Length == 0) throw new ArgumentException("Whoever is not in your list can only reach an agent for other people.");
                        if (n.Permission is not null) throw new ArgumentException("A terminal keeps the permission it was opened with. To limit a conversation, use an agent.");
                    }
                    else
                    {
                        var to = AgentOf(n.Agent);
                        n.Agent = to.Id;
                        if (n.Conversation.Length == 0 && !to.Serves) throw new ArgumentException("Whoever is not in your list can only reach an agent for other people. Turn that on in the agent first.");
                    }
                    lock (_lock)
                        if (n.Conversation.Length > 0 && _agents.Values.FirstOrDefault(x => x.Config.Inbox?.Conversation == n.Conversation) is { } own)
                            throw new ArgumentException($"This conversation already belongs to {own.Config.Name}.");
                }
                // A name that does not exist would wait forever. With the courier off there is no way to know, and the route is kept.
                if (n.Agent.Length > 0 && n.Conversation.Length > 0)
                {
                    List<ConversationView>? known = null;
                    try { known = await new Courier(_settings.CourierFolder, _store).Conversations(); } catch (InvalidOperationException e) { _store.Log($"route: {e.Message}"); }
                    if (known is not null && !known.Any(c => c.Account == n.Account && c.Alias == n.Conversation)) throw new ArgumentException($"There is no conversation {n.Conversation} in the account {n.Account}. See: atray routes");
                }
                n.Permission = n.Permission is null ? null : Permissions.Clean(n.Permission);
                lock (_lock)
                {
                    _settings.Routes.RemoveAll(x => x.Account == n.Account && x.Conversation == n.Conversation);
                    if (n.Agent.Length > 0) _settings.Routes.Add(n);
                    Store.Write(SettingsFile, _settings, FileJson.Default.Settings);
                }
                LoadAgents();
                return new() { Text = n.Agent.StartsWith(Deliveries.Prefix) ? Shares(n.Agent) : null };
            }
            case "save-agent":
                var saved = Checked(r.Agent);
                List<string> given;
                lock (_lock)
                {
                    var its = AgentOf(r.Id!);
                    if (r.Grant is { } seal)
                    {
                        its.Reload(); // the file as it is now, and not some seconds ago
                        if (its.Seal != seal) throw new InvalidOperationException($"What this agent asks for is not what was shown with that code, so nothing was granted. See what it is now with: atray edit-agent {its.Id} --grant");
                    }
                    if (saved.Name != its.Config.Name) Free(saved.Name, its);
                    if (NotTheirs(by, its, saved) is { Count: > 0 } more) throw new UnauthorizedAccessException($"Only the owner, or an agent with full permission, gives this to an agent: {Grants.Brief(more)}.");
                    given = its.Beyond(saved);
                    its.Give(saved);
                }
                LoadAgents();
                return new() { Text = given.Count > 0 ? Texts.T("Granted:", "Concedido:") + "\n" + Grants.All(given, saved) : null };
            case "browser": await Browser(r.Id!, r.Flag); return new();
            case "close-browser": if (!await _browsers.Close(BrowserOf(r.Id!).Key)) throw new InvalidOperationException("The browser is still open: a page or a download may be asking something."); return new();
            case "settings":
                var n2 = r.Settings ?? throw new ArgumentException("settings");
                if (!Path.IsPathFullyQualified(n2.AgentsFolder)) throw new ArgumentException("The agents folder needs a full path.");
                if (n2.Approvals is { } place)
                {
                    if (place.Account.Length == 0 || place.Conversation.Length == 0) throw new ArgumentException("Approvals need an account and a conversation.");
                    if ((_settings.Approvals?.Account, _settings.Approvals?.Conversation) != (place.Account, place.Conversation) && !(await new Courier(n2.CourierFolder, _store).Conversations()).Any(c => c.Account == place.Account && c.Alias == place.Conversation))
                        throw new ArgumentException($"There is no conversation {place.Conversation} in the account {place.Account}. See: atray routes");
                }
                n2.TerminalPermission = Permissions.Clean(n2.TerminalPermission);
                n2.SummaryAt = n2.SummaryAt.Length == 0 ? "" : Agenda.Time(n2.SummaryAt) ?? throw new ArgumentException("The time of the summary is as 19:00.");
                if (n2.SummaryAt.Length > 0 && n2.SummaryAt != _settings.SummaryAt && n2.Approvals is not { Conversation.Length: > 0 }) throw new ArgumentException("First choose the conversation of the approvals: the summary goes there.");
                if (n2.ReceivedAfter is < 0 or > 3600) throw new ArgumentException("The time to say that a message arrived goes from 0 (never) to 3600 seconds.");
                if (n2.HibernateAfter is < 0 or > 10_080) throw new ArgumentException("The time to hibernate goes from 0 (never) to 10080 minutes.");
                if (n2.WebPort is < 1024 or > 65535) throw new ArgumentException("The port of the web panel goes from 1024 to 65535.");
                n2.WebHosts = [.. n2.WebHosts.Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct()];
                if (n2.WebHosts.FirstOrDefault(h => !IsHostName(h)) is { } wrong) throw new ArgumentException($"This is not the name of a computer: {wrong}");
                n2.Computers = [.. n2.Computers.Select(h => h.Trim()).Where(h => h.Length > 0).Distinct()];
                if (n2.Computers.FirstOrDefault(h => !Remote.Valid(h)) is { } odd) throw new ArgumentException($"This computer name is not valid: {odd}");
                var follow = (n2.WebPanel, n2.WebPort) != (_settings.WebPanel, _settings.WebPort);
                n2.Groups = n2.Groups.Where(g => g.Name.Trim().Length > 0).DistinctBy(g => g.Name.Trim().ToLowerInvariant()).ToList();
                lock (_lock)
                {
                    var (was, to) = r.Text is { Length: > 0 } o && r.Id is { Length: > 0 } i && o != i ? (Walls.Group + o, Walls.Group + i) : ("", "");
                    // What an agent was not shown is still there.
                    if (by is not null && Walled) (n2.Groups, n2.Routes) = (_settings.Groups, _settings.Routes);
                    // The accounts are changed only by themselves: what was read a moment ago does not bring back a group that was turned off since.
                    n2.CopyBetween = _settings.CopyBetween;
                    // Who says nothing about the walls leaves them as they are.
                    n2.Walls = (n2.Walls ?? _settings.Walls) is { } walls ? Walls.Clean(walls.Select(w => new Wall { Of = w.Of == was ? to : w.Of, From = w.From == was ? to : w.From, Allow = w.Allow }), [.. n2.Groups.Select(g => g.Name)]) : null;
                    _chosen |= n2.AgentsFolder != _settings.AgentsFolder; // choosing it is saying yes to what is there
                    _settings = n2;
                    Store.Write(SettingsFile, _settings, FileJson.Default.Settings);
                    // A group that changed its name takes what is inside with it.
                    if (r.Text is { Length: > 0 } old && r.Id is { Length: > 0 } now && old != now)
                    {
                        foreach (var s in _saved.Where(s => s.Group == old)) s.Group = now;
                        SaveSaved();
                        foreach (var x in _agents.Values) x.Renamed(old, now);
                    }
                }
                LoadAgents();
                // One that had to take another port cannot stay in it when a proxy will look for it.
                if (!follow && Fixed && _panel.Running && _panel.Port != n2.WebPort) { _panel.Stop(); _ = Task.Run(async () => { try { await _panel.Start(n2.WebPort, true); } catch (Exception e) { _store.LogOnce("web panel", e); } }); }
                if (follow) { if (_panel.Running && n2.WebPanel && _panel.Port != n2.WebPort) _panel.Stop(); FollowPanel(); }
                return new();
            case "accounts":
                if (r.Trust is not null || r.Flag || r.Text is "on" or "off") Trust(r);
                return new() { Accounts = AccountsView.Of(_settings.CopyBetween, AccountFacts.Known(), _copies.Made(), r.Owner) };
            case "startup": Desktop.Current.StartsWithComputer = r.Flag; return new();
            case "recent": return new() { Recent = Recent.Claude(40) };
            case "quit": QuitAsked?.Invoke(); return new();
            default: throw new ArgumentException($"Unknown command: {r.Command}");
        }
    }

    private static AgentConfig Checked(AgentConfig? c)
    {
        if (c is null || c.Name.Trim().Length == 0) throw new ArgumentException("The agent needs a name.");
        _ = Cli.Get(c.Cli);
        foreach (var x in new[] { c.Model, c.Effort }) if (Cli.IsOption(x)) throw new ArgumentException($"A model or an effort cannot begin with a hyphen: {x!.Trim()}");
        c.Permission = Permissions.Clean(c.Permission);
        c.DailyTokens = c.DailyTokens <= 0 ? 0 : Math.Max(1000, c.DailyTokens);
        c.Account = string.IsNullOrWhiteSpace(c.Account) || c.Cli is not ("claude" or "codex") ? null : c.Account.Trim();
        if (c.Account is not null && !Accounts.Fits(c.Cli, c.Account, null)) throw new ArgumentException($"This account cannot be used here: {c.Account}");
        if (c.Service is { Enabled: true } s)
        {
            if (c.Cli is not ("claude" or "codex" or "opencode")) throw new ArgumentException("Only Claude Code, Codex and opencode can serve other people.");
            if (Cli.Get(c.Cli) is var cli && cli.PersonalRules(c.Account) is { } file) throw new ArgumentException(Agent.Personal(cli, file));
            (s.MessagesPerDay, s.TokensPerDay, c.Permission) = (Math.Clamp(s.MessagesPerDay, 1, 10_000), Math.Max(s.TokensPerDay, 1000), Permissions.Safe);
        }
        return c;
    }

    /// <summary>What these settings give to an agent, and who calls may not give. The permission is not here: it was already compared with the one of who calls, and the rest has no level to compare.</summary>
    private static List<string> NotTheirs(Caller? by, Agent its, AgentConfig c) => by is null || by.Permission == Permissions.Full ? [] : [.. its.Beyond(c).Where(x => !x.StartsWith("permission "))];

    /// <summary>Whose name, or id, reads the same as this one. Null when nobody's.</summary>
    private string? Namesake(string name, Agent? its)
    {
        var key = Grants.Alike(name);
        if (key.Length == 0) return null;
        if (key == Grants.Alike(Approvals.Signature)) return Approvals.Signature;
        lock (_lock) return _agents.Values.FirstOrDefault(a => a != its && (key == Grants.Alike(a.Config.Name) || key == Grants.Alike(a.Id)))?.Id;
    }

    /// <summary>It is by the name that the owner knows who asks for an approval, so a new one is of nobody else.</summary>
    private void Free(string name, Agent? its)
    {
        if (Namesake(name, its) is { } other) throw new ArgumentException($"This name reads the same as {other}, and it is by the name that you know who asks for something. Choose another one.");
    }

    private Agent AgentOf(string id)
    {
        lock (_lock)
            return _agents.GetValueOrDefault(id.ToLowerInvariant()) ?? _agents.Values.FirstOrDefault(a => a.Config.Name.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"There is no agent called {id}.");
    }

    private void SaveSaved() => Store.Write(SavedFile, _saved, FileJson.Default.ListSavedSession);

    /// <summary>What a shell gets from who opens it: it has no limits, and belongs to this computer only where a terminal can live without a window.</summary>
    private static void Plain(SavedSession s, Caller? by)
    {
        if (string.IsNullOrWhiteSpace(s.Host) && !Desktop.Current.OpensHidden) throw new ArgumentException("A plain shell of this computer is only for Linux. On another computer, by SSH, it opens from anywhere.");
        if (by is null) s.Permission = Permissions.Full;
        (s.Model, s.SessionId, s.Account, s.Hibernates) = (null, null, null, false);
    }

    /// <summary>Opens it if it is not open, without a window, and says how to see it: by its id where it lives in tmux, or by the process that has its console.</summary>
    private async Task<Response> See(string id)
    {
        var its = await Show(id, window: false);
        for (var i = 0; i < 40 && _terminals.Find(its) == 0 && Target(its).Live is null; i++) await Task.Delay(250);
        LiveSession? l;
        lock (_lock) l = _live.FirstOrDefault(x => IdOf(x) == its) ?? LiveBy(its);
        return new() { Id = its, Pid = l?.Pid };
    }

    private async Task<string> Show(string id, bool window = true)
    {
        void Bring(nint w) { if (window) Desktop.Current.Show(w); }
        SavedSession? s;
        LiveSession? l;
        Agent? agent;
        lock (_lock)
        {
            // The list may be ten seconds old, and opening what is already open would make a second session.
            _live = _terminals.Scan();
            agent = _agents.GetValueOrDefault(id);
            s = _saved.FirstOrDefault(x => x.Id == id);
            l = s is not null ? LiveOf(s) : _live.FirstOrDefault(x => (x.TrayId ?? $"p{x.Pid}") == id);
        }
        if (agent is not null)
        {
            _ = Working(agent.Id);
            id = TerminalId(agent);
            if (_terminals.Find(id) is var open and not 0) { Bring(open); return id; }
            // A copy of the conversation: the agent keeps using the original when a message arrives.
            var c = agent.Config;
            await OpenTerminal(new() { Id = id, Name = c.Name, Cli = c.Cli, Folder = agent.Folder, SessionId = agent.SessionId, Account = c.Account, Model = c.Model, Permission = c.Permission }, window, fresh: agent.SessionId is null, fork: true);
            return id;
        }
        // Its window is looked for first: the CLI inside may still be starting.
        var w = WindowOf(id);
        if (w == 0 && l is not null) w = _terminals.HostOf(l.Pid);
        if (w != 0 && (l is not null || Starting(id) || s?.Cli == Cli.Shell)) { Bring(w); return l?.TrayId ?? id; }
        if (!window && l is not null) return id; // opened elsewhere: its console may still be seen
        if (w != 0) Desktop.Current.Close(w); // the program has ended and Windows Terminal kept the window with its last words
        if (l is not null) throw new InvalidOperationException("This session has no window here: it runs inside another program.");
        if (s is null) throw new ArgumentException("This session has already ended.");
        if (Starting(id)) return id; // two clicks while the window opens do not make two sessions
        await OpenTerminal(s, window);
        return id;
    }

    private nint WindowOf(string id)
    {
        lock (_lock)
        {
            if (_agents.TryGetValue(id, out var a)) return _terminals.Find(TerminalId(a));
            var s = _saved.FirstOrDefault(x => x.Id == id);
            return _terminals.Find((s is null ? null : LiveOf(s)?.TrayId) ?? id);
        }
    }

    private void HideTerminal(string id)
    {
        if (ShownIn(id) is var w and not 0) Desktop.Current.Hide(w);
        else throw new InvalidOperationException("The window of this terminal cannot be hidden here. Keep it in Agent Tray, close it and open it from here.");
    }

    /// <summary>The window where it is: its own or, for one opened elsewhere, the one it shares with other tabs.</summary>
    private nint ShownIn(string id)
    {
        if (WindowOf(id) is var w and not 0) return w;
        LiveSession? l;
        lock (_lock) l = _saved.FirstOrDefault(x => x.Id == id) is { } s ? LiveOf(s) : _live.FirstOrDefault(x => $"p{x.Pid}" == id);
        return l is null ? 0 : _terminals.HostOf(l.Pid);
    }

    private void HideAll()
    {
        List<LiveSession> all;
        lock (_lock) all = [.. _live];
        foreach (var w in all.Select(l => _terminals.Find(l.TrayId ?? "-") is var own and not 0 ? own : _terminals.HostOf(l.Pid)).Where(w => w != 0).Distinct())
            if (Desktop.Current.IsWindowVisible(w)) Desktop.Current.Hide(w);
    }

    /// <summary>The terminals that are closing because someone asked: nothing that waits for them opens them meanwhile.</summary>
    private readonly HashSet<string> _shutting = [];

    /// <summary>The terminals that someone closed, until they are opened again: what comes back after a restart does not insist on them.</summary>
    private readonly HashSet<string> _closed = [];
    internal bool WasClosed(string id) { lock (_lock) return _closed.Contains(id); }

    /// <summary>Returns when it is closed, or throws. What it was asked to do ends with it: a task in its queue would open it again. The text says what else will.</summary>
    private async Task<string?> Close(string id, string by)
    {
        string queue;
        lock (_lock) queue = _agents.TryGetValue(id, out var a) ? TerminalId(a) : id;
        lock (_shutting) if (!_shutting.Add(queue)) throw new InvalidOperationException("It is already closing.");
        try
        {
            if (WindowOf(id) is var w and not 0)
            {
                lock (_lock) _closed.Add(id);
                if (!await Shut(() => Desktop.Current.IsWindow(w), () => Desktop.Current.Close(w), () => { if (Desktop.Current.HasScreen) Desktop.Current.Show(w); }, TimeSpan.FromSeconds(3)))
                {
                    lock (_lock) _closed.Remove(id);
                    throw new InvalidOperationException("It is still open: its window did not close. It may be asking something. See it with: atray show " + id);
                }
            }
            else
            {
                lock (_lock) if (!_saved.Any(s => s.Id == id) || LiveBy(id) is not null) throw new InvalidOperationException("Close this one in its own window.");
                if (IsAsleep(id)) lock (_lock) { foreach (var s in _saved.Where(s => s.Id == id)) s.Asleep = false; SaveSaved(); }
            }
            return _deliveries.Closed(queue, by) is var n and > 0 ? $"ok, but it opens again by itself, hidden: {n} {(n == 1 ? "message" : "messages")} of a conversation still without an answer" : null;
        }
        finally { lock (_shutting) _shutting.Remove(queue); }
    }

    /// <summary>Windows Terminal may not hear it, more so in a window that was never shown. And it may be asking something: then it is shown, and asked again.</summary>
    internal static async Task<bool> Shut(Func<bool> open, Action close, Action show, TimeSpan wait)
    {
        for (var i = 0; i < 4; i++)
        {
            if (i > 0) { show(); await Task.Delay(wait / 6); }
            close();
            for (var j = 0; j < 30; j++)
            {
                if (!open()) return true;
                await Task.Delay(wait / 30);
            }
        }
        return !open();
    }

    private (string Key, BrowserConfig Config) BrowserOf(string id)
    {
        lock (_lock)
        {
            var group = id.StartsWith("group:") ? _settings.Groups.FirstOrDefault(g => g.Name == id[6..]) : null;
            return group is not null ? ("group-" + Store.Slug(group.Name), group.Browser ?? new()) : (AgentOf(id).Id, AgentOf(id).Config.Browser ?? new());
        }
    }

    private async Task Browser(string id, bool hide)
    {
        if (!id.StartsWith("group:")) _ = Working(id);
        var (key, b) = BrowserOf(id);
        if (hide) _browsers.Hide(key); else await _browsers.Show(key, b);
    }

    /// <summary>Nothing stays hidden without a way back.</summary>
    public void Dispose()
    {
        _end.Cancel();
        _agenda.Dispose();
        EndErrands();
        _panel.Dispose();
        _terminals.RevealAll();
        lock (_lock)
        {
            foreach (var a in _agents.Values) a.Quit();
            foreach (var b in _inboxes.Values.Concat<Listener>(_routers.Values)) b.Dispose();
            if (_closing || !Desktop.Current.HasScreen) return;
            foreach (var w in _live.Select(l => _terminals.Find(l.TrayId ?? "-") is var own and not 0 ? own : _terminals.HostOf(l.Pid)).Where(w => w != 0).Distinct())
                if (!Desktop.Current.IsWindowVisible(w)) Desktop.Current.Show(w);
        }
        _browsers.ShowAll();
    }
}
