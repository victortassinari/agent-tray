using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>Talks to whatsapp-agent-courier, which carries the messages of WhatsApp and Telegram.</summary>
public sealed class Courier(string folder, Store store)
{
    public string Folder => folder;
    public bool Installed => folder.Length > 0 && File.Exists(Path.Combine(folder, "client", "courier.py"));

    public ProcessStartInfo Client(params string[] args)
    {
        var s = Agent.StartInfo(new(Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") ?? throw new InvalidOperationException("Python was not found in PATH."), [Path.Combine(folder, "client", "courier.py"), .. args], null), folder);
        s.Environment["PYTHONUTF8"] = "1";
        return s;
    }

    private async Task<(int Code, string Output, string Error)> Run(ProcessStartInfo start, TimeSpan time)
    {
        using var p = new Process { StartInfo = start };
        p.Start();
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(time);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(true); return (-1, "", "The courier did not answer."); }
        return (p.ExitCode, (await output).Trim(), (await errors).Trim());
    }

    /// <summary>
    /// Sends one message, to a conversation or as the answer to a message: then the courier takes it back to the account and the conversation it came
    /// from, which is the only way to reach someone who is not in its list. False when it was refused.
    /// </summary>
    public async Task<bool> Say(string agent, string project, string? to, string? answers, string text, bool voice)
    {
        // Someone is waiting for this answer: it does not wait for the end of the quiet hours. The hyphens separate the options from a text that may start with one.
        var where = answers is not null ? new[] { "--reply-to", answers } : ["--to", to!];
        var r = await Run(Client(["--agent", agent, "--project", project, voice ? "speak" : "notify", .. where, "--urgent", "--", text]), TimeSpan.FromMinutes(6));
        if (r.Code is 0 or 3) return true; // 3: the courier has it, and sends it when it can
        var why = Agent.Short(r.Error + r.Output, 300) is { Length: > 0 } e ? e : "The courier did not take the message.";
        store.Log($"courier {(voice ? "speak" : "notify")}: exit {r.Code}");
        return r.Code == 1 || voice ? false : throw new InvalidOperationException(why);
    }

    /// <summary>Asks for an approval, or answers about one. False when the text itself was refused. It throws when it did not go out.</summary>
    internal async Task<bool> Notify(string project, string? to, string? answers, string text, bool urgent)
    {
        var where = answers is not null ? new[] { "--reply-to", answers } : ["--to", to!];
        var r = await Run(Client(["--agent", Approvals.Signature, "--project", project, "notify", .. where, .. urgent ? new[] { "--urgent" } : [], "--", text]), TimeSpan.FromMinutes(2));
        if (r.Code is 0 or 3) return true;
        if (r.Error.StartsWith("REFUSED")) return false;
        throw new InvalidOperationException(Agent.Short(r.Error + r.Output, 300) is { Length: > 0 } e ? e : "The courier did not take the message.");
    }

    /// <summary>Every conversation of every account, and one line for whoever is in none.</summary>
    public async Task<List<ConversationView>> Conversations()
    {
        if (!Installed) throw new InvalidOperationException("The courier folder is not set. See the settings.");
        var accounts = await Run(Client("accounts", "--json"), TimeSpan.FromSeconds(20));
        if (accounts.Code == 2) throw new InvalidOperationException("This courier cannot list its conversations yet. Update it: npm run update");
        if (accounts.Code != 0) throw new InvalidOperationException(Agent.Short(accounts.Error, 300));
        var talks = await Run(Client("conversations", "--json"), TimeSpan.FromSeconds(20));
        if (talks.Code != 0) throw new InvalidOperationException(Agent.Short(talks.Error, 300));
        return Parse(accounts.Output, talks.Output);
    }

    internal static List<ConversationView> Parse(string accounts, string conversations)
    {
        static string Get(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        using var a = JsonDocument.Parse(accounts);
        using var c = JsonDocument.Parse(conversations);
        var r = new List<ConversationView>();
        foreach (var x in a.RootElement.GetProperty("accounts").EnumerateArray())
        {
            var (id, channel, state) = (Get(x, "id"), Get(x, "channel"), Get(x, "state"));
            foreach (var t in c.RootElement.GetProperty("conversations").EnumerateArray().Where(t => Get(t, "account") == id))
                r.Add(new() { Account = id, Channel = channel, State = state, Alias = Get(t, "alias"), Label = Get(t, "label"), Kind = Get(t, "kind") });
            r.Add(new() { Account = id, Channel = channel, State = state, Label = Get(x, "label"), Kind = "others" });
        }
        return r;
    }

    /// <summary>Creates a group with only the owner in it. It answers after WhatsApp does.</summary>
    public async Task CreateGroup(string alias, string project, string name)
    {
        if (!Installed) throw new InvalidOperationException("The courier folder is not set. See the settings.");
        var node = Programs.Find("node") ?? throw new InvalidOperationException("Node.js was not found in PATH.");
        var r = await Run(Agent.StartInfo(new(node, [Path.Combine("src", "start.mjs"), "courier", "--create-group", alias, project, name], null), folder), TimeSpan.FromMinutes(2));
        if (r.Code != 0) throw new InvalidOperationException($"The group was not created: {Agent.Short(r.Error + r.Output, 300)}");
    }

    /// <summary>WhatsApp notices hold 1500 characters: cuts at paragraphs, then lines, then spaces.</summary>
    internal static List<string> Split(string text, int max = 1400)
    {
        var r = new List<string>();
        var rest = text.Trim();
        while (rest.Length > max)
        {
            var cut = new[] { "\n\n", "\n", " " }.Select(s => rest.LastIndexOf(s, max, StringComparison.Ordinal)).FirstOrDefault(i => i > max / 3, max);
            if (char.IsHighSurrogate(rest[cut - 1])) cut--;
            r.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }
        if (rest.Length > 0) r.Add(rest);
        return r;
    }

}

/// <summary>What one line of the courier asks for.</summary>
/// <param name="Project">With <paramref name="For"/>, the project of who it answers.</param>
/// <param name="Words">What the person wrote.</param>
internal readonly record struct Incoming(string Account, string Conversation, string? Authority, string? Command, string? For, string? Project, string Words, QueuedMessage Message)
{
    /// <summary>It answers, or calls by name, another program.</summary>
    public bool IsFor(string? agent) => For is null || For.Equals(agent, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The courier computes `authority` from the number the server gives; the text cannot change it. Null means a message that must not wake anyone:
    /// forwarded, or from an unknown sender.
    /// </summary>
    public static Incoming? Read(string line)
    {
        using var j = JsonDocument.Parse(line);
        var e = j.RootElement;
        string? Get(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (Get("id") is not { } id || Get("conversation") is not { } conversation) return null;
        var authority = Get("authority") is "owner" or "execute" or "read" or "guest" ? Get("authority") : null;
        var text = (Get("text") ?? "").Trim().ToLowerInvariant();
        var command = authority is "owner" or "execute" && text is "/stop" or "/new" or "/status" ? text : null;
        var to = e.TryGetProperty("for", out var f) && f.ValueKind == JsonValueKind.Object && f.TryGetProperty("agent", out var a) && a.GetString() is { Length: > 0 } name && name != "*" ? name : null;
        return new(Get("account") ?? "", conversation, authority, command, to, to is not null && f.TryGetProperty("project", out var j2) ? j2.GetString() : null, Get("text") ?? "", new()
        {
            Id = id, Text = line, Reply = true, Voice = Get("reply_with") == "voice", At = DateTimeOffset.Now,
            Guest = authority == "guest", Permission = authority is "read" or "guest" ? Permissions.Safe : null, // whoever may only read cannot make the agent act
        });
    }
}

/// <summary>
/// Listens to the courier with its own client, not with the model: waiting costs no tokens. Comes back by itself when it falls.
/// </summary>
public abstract class Listener(string key, Courier courier, Store store) : IDisposable
{
    private readonly CancellationTokenSource _end = new();
    private Process? _process;
    public string? Problem { get; private set; }
    /// <summary>What this was started with, to notice a change in the settings.</summary>
    public string Key => key;

    /// <summary>Takes the answers to what waits for approval, before any agent sees them.</summary>
    internal Func<Incoming, bool>? Approval { get; init; }

    protected abstract string[] Arguments { get; }
    internal abstract Task Receive(string line);

    public void Start() => _ = Task.Run(Listen);

    private async Task Listen()
    {
        var wait = 2;
        while (!_end.IsCancellationRequested)
        {
            var began = Environment.TickCount64;
            try
            {
                using var p = new Process { StartInfo = courier.Client(Arguments) };
                p.Start();
                _process = p;
                p.StandardInput.Close();
                var errors = p.StandardError.ReadToEndAsync();
                Problem = null;
                while (await p.StandardOutput.ReadLineAsync(_end.Token) is { } line)
                    try { await Receive(line); }
                    catch (Exception e) when (e is JsonException or IOException or InvalidOperationException) { store.Log($"listener {key}: {e.GetType().Name}"); }
                await p.WaitForExitAsync(_end.Token);
                Problem = Agent.Short((await errors).Trim(), 300);
                if (Problem.Length == 0) Problem = "The listener stopped.";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Problem = e.Message; }
            store.Log($"listener {key} stopped: {Problem}");
            wait = Environment.TickCount64 - began > 60_000 ? 2 : Math.Min(wait * 2, 120);
            try { await Task.Delay(TimeSpan.FromSeconds(wait), _end.Token); } catch (OperationCanceledException) { return; }
        }
    }

    internal static void Give(Agent agent, Incoming m)
    {
        void Answer(string text) => agent.Say(m.Message, text);
        switch (m.Command)
        {
            // The owner stops everything; someone else, only what they asked for.
            case "/stop": Answer(agent.Stop(m.Authority == "owner" ? null : m.Message.From) ? "⏹️ OK" : "💤"); return;
            case "/new": agent.NewConversation(m.Message.From); Answer("🆕 OK"); return;
            case "/status": Answer(agent.Working ? $"⚙️ {(agent.Doing.Length > 0 ? agent.Doing : "…")} · +{Math.Max(0, agent.Queued - 1)}" : "💤"); return;
        }
        if (agent.WithinLimit(m.Message.From, out var first)) { agent.Ask(m.Message); return; }
        if (!first) return;
        agent.Note("info", $"Over the limit of the day: {m.Conversation}");
        Answer(agent.LimitText);
    }

    public void Dispose()
    {
        _end.Cancel();
        try { _process?.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>The own conversation of an agent.</summary>
public sealed class Inbox(Agent agent, Courier courier, Store store) : Listener(KeyOf(agent, courier.Folder), courier, store)
{
    public static string KeyOf(Agent a, string folder) => $"{folder}|{a.Config.Name}|{a.Config.Inbox?.Conversation}|{a.Config.Inbox?.Project}";
    protected override string[] Arguments => ["--agent", agent.Config.Name, "--project", agent.Config.Inbox!.Project, "listen"];

    internal override Task Receive(string line)
    {
        if (Incoming.Read(line) is { } x && Approval?.Invoke(x) == true) return Task.CompletedTask;
        if (Incoming.Read(line) is { Authority: "owner" or "execute" or "read" } m && m.Conversation == agent.Config.Inbox!.Conversation) Give(agent, m);
        return Task.CompletedTask;
    }
}

/// <summary>One account of the courier: hands each message to the agent of its route. <paramref name="find"/> gives the agent for an id.</summary>
public sealed class Router(string account, Courier courier, Store store, Func<List<RouteConfig>> routes, Func<string, Agent?> find, Func<string, SavedSession?> terminal, Action<string, QueuedMessage> deliver) : Listener($"{courier.Folder}|{account}", courier, store)
{
    private readonly Store _store = store;
    protected override string[] Arguments => ["--agent", "Agent Tray", "--project", "routes", "listen", "--account", account];

    /// <summary>
    /// The route of a message, or null. The one for whoever is in no other takes strangers and registered people without an agent, but never what the
    /// owner wrote or what already goes to another program.
    /// </summary>
    internal static RouteConfig? Choose(string account, IEnumerable<RouteConfig> routes, Incoming m, Func<string, string?> nameOf, Func<string, string?>? projectOf = null)
    {
        if (m.Authority is null) return null;
        var mine = routes.Where(r => r.Account == account && r.Agent.Length > 0).ToList();
        if (m.Authority != "guest" && mine.FirstOrDefault(r => r.Conversation.Length > 0 && r.Conversation == m.Conversation) is { } own) return m.IsFor(nameOf(own.Agent))
            // The session in that terminal also writes by itself, with the name of its CLI and the folder as the project. Who quotes that is talking to it.
            || m.Project is { Length: > 0 } p && p.Equals(projectOf?.Invoke(own.Agent), StringComparison.OrdinalIgnoreCase) ? own : null;
        return m.Authority == "guest" || m.Authority != "owner" && m.For is null ? mine.FirstOrDefault(r => r.Conversation.Length == 0) : null;
    }

    internal override Task Receive(string line)
    {
        if (Incoming.Read(line) is { } x && Approval?.Invoke(x) == true) return Task.CompletedTask;
        if (Incoming.Read(line) is not { } m || Choose(account, routes(), m, id => find(id)?.Config.Name ?? terminal(id)?.Name, id => terminal(id) is { } t ? Path.GetFileName(t.Folder.TrimEnd('/', '\\')) : null) is not { } route) return Task.CompletedTask;
        m.Message.From = $"{account}/{m.Conversation}";
        if (terminal(route.Agent) is { } t)
        {
            // What is typed there counts as typed by the person, so only who may give orders gets there.
            if (m.Authority is "owner" or "execute" && route.Conversation.Length > 0) deliver(t.Id, m.Message);
            else _store.Log($"route {account}: someone who may only read wrote to a terminal");
            return Task.CompletedTask;
        }
        if (find(route.Agent) is not { } agent) return Task.CompletedTask;
        // With a mistake in its agent.json the message waits for the correction. Turned off is what the person wanted.
        if (!agent.Config.Enabled) { agent.Note("info", $"Turned off: a message of {m.Conversation} was left out"); return Task.CompletedTask; }
        if (route.Conversation.Length == 0 && !agent.Serves) { _store.Log($"route {account}: {agent.Id} is not an agent for other people"); return Task.CompletedTask; }
        if (route.Permission is { } p && (m.Message.Permission is null || Permissions.Rank(p) < Permissions.Rank(m.Message.Permission))) m.Message.Permission = p;
        Give(agent, m);
        return Task.CompletedTask;
    }
}
