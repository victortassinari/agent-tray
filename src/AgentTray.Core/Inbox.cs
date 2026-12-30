using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// Listens to one conversation of whatsapp-agent-courier for an agent. The courier's own client waits, not the model: an idle inbox costs no tokens.
/// </summary>
public sealed class Inbox(Agent agent, string courierFolder, Store store) : IDisposable
{
    private readonly CancellationTokenSource _end = new();
    private Process? _process;
    public string? Problem { get; private set; }
    /// <summary>What this was started with, to notice a change in the settings.</summary>
    public string Key { get; } = KeyOf(agent, courierFolder);
    public static string KeyOf(Agent a, string folder) => $"{folder}|{a.Config.Name}|{a.Config.Inbox?.Conversation}|{a.Config.Inbox?.Project}";

    public void Start()
    {
        agent.Reply = (_, text, voice) => Send(text, voice);
        _ = Task.Run(Listen);
    }

    private ProcessStartInfo Courier(params string[] args)
    {
        var s = Agent.StartInfo(new(Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") ?? throw new InvalidOperationException("Python was not found in PATH."), [Path.Combine(courierFolder, "client", "courier.py"), "--agent", agent.Config.Name, "--project", agent.Config.Inbox!.Project, .. args], null), courierFolder);
        s.Environment["PYTHONUTF8"] = "1";
        return s;
    }

    private async Task Listen()
    {
        var wait = 2;
        while (!_end.IsCancellationRequested)
        {
            var began = Environment.TickCount64;
            try
            {
                using var p = new Process { StartInfo = Courier("listen") };
                p.Start();
                _process = p;
                p.StandardInput.Close();
                var errors = p.StandardError.ReadToEndAsync();
                Problem = null;
                while (await p.StandardOutput.ReadLineAsync(_end.Token) is { } line)
                    try { await Receive(line); }
                    catch (Exception e) when (e is JsonException or IOException) { store.Log($"inbox {agent.Id}: {e.GetType().Name}"); }
                await p.WaitForExitAsync(_end.Token);
                Problem = Agent.Short((await errors).Trim(), 300);
                if (Problem.Length == 0) Problem = "The listener stopped.";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Problem = e.Message; }
            store.Log($"inbox {agent.Id} stopped: {Problem}");
            wait = Environment.TickCount64 - began > 60_000 ? 2 : Math.Min(wait * 2, 120);
            try { await Task.Delay(TimeSpan.FromSeconds(wait), _end.Token); } catch (OperationCanceledException) { return; }
        }
    }

    internal async Task Receive(string line)
    {
        if (Parse(line, agent.Config.Inbox!.Conversation) is not { } m) return;
        switch (m.Command)
        {
            case "/stop": await Send(agent.Stop() ? "⏹️ OK" : "💤", false); break;
            case "/new": agent.NewConversation(); await Send("🆕 OK", false); break;
            case "/status": await Send(agent.Working ? $"⚙️ {(agent.Doing.Length > 0 ? agent.Doing : "…")} · +{Math.Max(0, agent.Queued - 1)}" : "💤", false); break;
            default: agent.Ask(m.Message); break;
        }
    }

    internal readonly record struct Parsed(QueuedMessage Message, string? Command);

    /// <summary>
    /// Null for what must not wake the agent: another conversation, or a message without authority (forwarded, unknown sender). The courier computes
    /// `authority` from the number the server gives; the text cannot change it.
    /// </summary>
    internal static Parsed? Parse(string line, string conversation)
    {
        using var j = JsonDocument.Parse(line);
        var e = j.RootElement;
        string? Get(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (Get("id") is not { } id || Get("conversation") != conversation) return null;
        var authority = Get("authority");
        if (authority is not ("owner" or "execute" or "read")) return null;
        var text = (Get("text") ?? "").Trim().ToLowerInvariant();
        var command = authority != "read" && text is "/stop" or "/new" or "/status" ? text : null;
        return new(new() { Id = id, Text = line, Reply = true, Voice = Get("reply_with") == "voice", At = DateTimeOffset.Now }, command);
    }

    private async Task Send(string text, bool voice)
    {
        var to = agent.Config.Inbox!.Conversation;
        if (voice && text.Length <= 1000 && await Call("speak", "--to", to, "--urgent", text) == 0) return;
        foreach (var part in Split(text))
            // Someone is waiting for this answer: it does not wait for the end of the quiet hours.
            if (await Call("notify", "--to", to, "--urgent", part) != 0) throw new InvalidOperationException(Problem ?? "courier");
    }

    private async Task<int> Call(params string[] args)
    {
        // The hyphens separate the options from a text that may start with one.
        using var p = new Process { StartInfo = Courier([.. args[..^1], "--", args[^1]]) };
        p.Start();
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(true); return -1; }
        if (p.ExitCode != 0) store.Log($"courier {args[0]} {agent.Id}: {Agent.Short((await errors + await output).Trim(), 200)}");
        return p.ExitCode;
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

    public void Dispose()
    {
        _end.Cancel();
        try { _process?.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
