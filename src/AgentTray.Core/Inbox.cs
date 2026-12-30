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

    /// <summary>Sends an answer, by voice when that is how the person wrote.</summary>
    public async Task Say(string agent, string project, string to, string text, bool voice)
    {
        // Someone is waiting for this answer: it does not wait for the end of the quiet hours. The hyphens separate the options from a text that may start with one.
        async Task<(int Code, string Output, string Error)> Call(string how, string what) => await Run(Client("--agent", agent, "--project", project, how, "--to", to, "--urgent", "--", what), TimeSpan.FromMinutes(6));
        if (voice && text.Length <= 1000)
        {
            var r = await Call("speak", text);
            if (r.Code == 0) return;
            store.Log($"courier speak {to}: {Agent.Short(r.Error + r.Output, 200)}");
        }
        foreach (var part in Split(text))
        {
            var r = await Call("notify", part);
            if (r.Code != 0) throw new InvalidOperationException(Agent.Short(r.Error + r.Output, 300) is { Length: > 0 } e ? e : "courier");
        }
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
        foreach (var x in a.RootElement.EnumerateArray())
        {
            var (id, channel, state) = (Get(x, "id"), Get(x, "channel"), Get(x, "state"));
            foreach (var t in c.RootElement.EnumerateArray().Where(t => Get(t, "account") == id))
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
internal readonly record struct Incoming(string Conversation, string? Authority, string? Command, bool ForAnother, QueuedMessage Message)
{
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
        return new(conversation, authority, command, e.TryGetProperty("for", out var f) && f.ValueKind == JsonValueKind.Object, new()
        {
            Id = id, Text = line, Reply = true, Voice = Get("reply_with") == "voice", At = DateTimeOffset.Now,
            Permission = authority is "read" or "guest" ? Permissions.Safe : null, // whoever may only read cannot make the agent act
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

    internal static async Task Give(Agent agent, Incoming m)
    {
        Task Answer(string text) => agent.Reply?.Invoke(m.Message, text, false) ?? Task.CompletedTask;
        switch (m.Command)
        {
            case "/stop": await Answer(agent.Stop() ? "⏹️ OK" : "💤"); return;
            case "/new": agent.NewConversation(m.Message.From); await Answer("🆕 OK"); return;
            case "/status": await Answer(agent.Working ? $"⚙️ {(agent.Doing.Length > 0 ? agent.Doing : "…")} · +{Math.Max(0, agent.Queued - 1)}" : "💤"); return;
        }
        if (agent.WithinLimit(m.Message.From, out var first)) { agent.Ask(m.Message); return; }
        if (!first) return;
        agent.Note("info", $"Over the limit of the day: {m.Conversation}");
        await Answer(agent.Config.Service is { LimitText.Length: > 0 } s ? s.LimitText : Texts.T("That is all I can answer today. A person will see your message.", "Por hoje não consigo responder mais. Uma pessoa vai ver a sua mensagem."));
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

    internal override Task Receive(string line) =>
        Incoming.Read(line) is { Authority: "owner" or "execute" or "read" } m && m.Conversation == agent.Config.Inbox!.Conversation ? Give(agent, m) : Task.CompletedTask;
}

/// <summary>One account of the courier: hands each message to the agent of its route. <paramref name="find"/> gives the agent for an id.</summary>
public sealed class Router(string account, Courier courier, Store store, Func<List<RouteConfig>> routes, Func<string, Agent?> find) : Listener($"{courier.Folder}|{account}", courier, store)
{
    private readonly Store _store = store;
    protected override string[] Arguments => ["--agent", "Agent Tray", "--project", "routes", "listen", "--account", account];

    /// <summary>
    /// The route of a message, or null. The one for whoever is in no other takes strangers and registered people without an agent, but never what the
    /// owner wrote or what already goes to another program.
    /// </summary>
    internal static RouteConfig? Choose(string account, IEnumerable<RouteConfig> routes, Incoming m)
    {
        if (m.Authority is null) return null;
        var mine = routes.Where(r => r.Account == account && r.Agent.Length > 0).ToList();
        if (m.Authority != "guest" && mine.FirstOrDefault(r => r.Conversation.Length > 0 && r.Conversation == m.Conversation) is { } own) return own;
        return m.Authority == "guest" || m.Authority != "owner" && !m.ForAnother ? mine.FirstOrDefault(r => r.Conversation.Length == 0) : null;
    }

    internal override async Task Receive(string line)
    {
        if (Incoming.Read(line) is not { } m || Choose(account, routes(), m) is not { } route || find(route.Agent) is not { Problem: null, Config.Enabled: true } agent) return;
        if (route.Conversation.Length == 0 && !agent.Serves) { _store.Log($"route {account}: {agent.Id} is not an agent for other people"); return; }
        m.Message.From = $"{account}/{m.Conversation}";
        if (route.Permission is { } p && (m.Message.Permission is null || Permissions.Rank(p) < Permissions.Rank(m.Message.Permission))) m.Message.Permission = p;
        await Give(agent, m);
    }
}
