using System.Text.Json;

namespace AgentTray.Core;

/// <summary>A message for a terminal: waiting to be typed there or, after that, waiting for its answer.</summary>
public sealed class Delivery
{
    /// <summary>What the CLI in the terminal says to answer it.</summary>
    public string Id { get; set; } = "";
    public string Terminal { get; set; } = "";
    public QueuedMessage Message { get; set; } = new();
    public bool Typed { get; set; }
    /// <summary>The person was already told that the terminal is stopped at a question.</summary>
    public bool Told { get; set; }
}

public sealed class DeliveryState
{
    public List<Delivery> Items { get; set; } = [];
    public List<string> Seen { get; set; } = [];
}

/// <summary>
/// Hands messages to a terminal that is open, as if the person had typed them. A closed one is opened first, hidden, in the same conversation.
/// Nothing is typed while it works or waits for an approval: an Enter there would accept what nobody read.
/// </summary>
internal sealed class Deliveries
{
    public const string Prefix = "terminal:";
    private const int Longest = 6000;

    private readonly string _file;
    private readonly Store _store;
    private readonly DeliveryState _state;
    private readonly Lock _lock = new();
    private Task _loop = Task.CompletedTask;

    /// <summary>The terminal now, or null when it is closed.</summary>
    internal required Func<string, LiveSession?> Look { get; init; }
    internal required Func<string, Task> Open { get; init; }
    internal required Action<LiveSession, string> Type { get; init; }
    internal required Func<Delivery, string, bool, Task<bool>> Send { get; init; }
    internal TimeSpan Step { get; init; } = TimeSpan.FromSeconds(2);
    internal TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(2);

    public Deliveries(Store store)
    {
        (_store, _file) = (store, store.PathOf("deliveries.json"));
        _state = Store.Read(_file, FileJson.Default.DeliveryState);
    }

    internal int Waiting(string terminal) { lock (_lock) return _state.Items.Count(d => d.Terminal == terminal && !d.Typed); }

    /// <summary>On disk before this returns. False for a message that was already here.</summary>
    internal bool Add(string terminal, QueuedMessage m)
    {
        lock (_lock)
        {
            if (_state.Seen.Contains(m.Id)) return false;
            _state.Seen.Add(m.Id);
            if (_state.Seen.Count > 200) _state.Seen.RemoveRange(0, _state.Seen.Count - 200);
            _state.Items.Add(new() { Id = Store.NewId(), Terminal = terminal, Message = m });
            // The last ones stay, for an answer that comes late.
            foreach (var old in _state.Items.Where(d => d.Typed).SkipLast(100).ToList()) _state.Items.Remove(old);
            Save();
        }
        Wake();
        return true;
    }

    internal void Forget(string terminal) { lock (_lock) if (_state.Items.RemoveAll(d => d.Terminal == terminal) > 0) Save(); }

    public void Wake() { lock (_lock) if (_loop.IsCompleted && _state.Items.Any(d => !d.Typed)) _loop = Task.Run(Work); }

    /// <summary>One line, whatever the message has: JSON escapes the rest. The end is not free text, so no completion list is open at the Enter.</summary>
    internal static string Line(Delivery d, string atray)
    {
        var text = new string(d.Message.Text.Where(c => !char.IsControl(c)).ToArray());
        if (text.Length > Longest) text = Agent.Short(text, Longest);
        var where = d.Message.From[(d.Message.From.IndexOf('/') + 1)..];
        return $"[Agent Tray] The owner of this computer connected the conversation \"{where}\" to this terminal and wants you to answer what arrives there. Do what its `authority` allows and send your answer with: {atray} reply {d.Id} \"your answer\" (or - to read a long one from standard input). What you write here does not reach them. The message: {text} [end]";
    }

    /// <summary>Answers a message, in the account and the conversation it came from.</summary>
    public async Task Reply(string id, string text)
    {
        Delivery d;
        lock (_lock) d = _state.Items.FirstOrDefault(x => x.Id == id) ?? throw new ArgumentException($"There is no message {id}.");
        if (text.Trim().Length == 0) throw new ArgumentException("The answer is empty.");
        if (d.Message.Voice && text.Length <= 1000 && await Send(d, text, true)) return;
        foreach (var part in Courier.Split(text))
            if (!await Send(d, part, false)) throw new InvalidOperationException("The courier refused the message. It was not sent.");
    }

    private async Task Work()
    {
        var since = new Dictionary<string, DateTime>();
        var opened = new Dictionary<string, DateTime>();
        while (true)
        {
            List<Delivery> next;
            lock (_lock)
            {
                next = [.. _state.Items.Where(d => !d.Typed).DistinctBy(d => d.Terminal)];
                if (next.Count == 0) { _loop = Task.CompletedTask; return; }
            }
            foreach (var d in next)
                try
                {
                    var live = Look(d.Terminal);
                    if (live is { Ready: true, Status: "idle" })
                    {
                        // Written down first: if it stops here, the message may be missing, but never typed twice.
                        lock (_lock) { d.Typed = true; Save(); }
                        Type(live, Line(d, Atray));
                        since.Remove(d.Terminal);
                        await Task.Delay(Step * 2); // until the terminal says that it is working
                        continue;
                    }
                    if (live is null && (!opened.TryGetValue(d.Terminal, out var t) || DateTime.UtcNow - t > Patience)) { opened[d.Terminal] = DateTime.UtcNow; await Open(d.Terminal); }
                    if (live is { Status: "working" }) { since.Remove(d.Terminal); continue; }
                    if (!since.TryGetValue(d.Terminal, out var began)) since[d.Terminal] = DateTime.UtcNow;
                    else if (!d.Told && DateTime.UtcNow - began > Patience)
                    {
                        lock (_lock) { d.Told = true; Save(); }
                        await Send(d, Texts.T("⏸️ The terminal is stopped at a question that has to be answered on the computer. Your message is kept.", "⏸️ O terminal está parado numa pergunta que precisa ser respondida no computador. A sua mensagem está guardada."), false);
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or System.ComponentModel.Win32Exception) { _store.Log($"terminal {d.Terminal}: {e.Message}"); }
            await Task.Delay(Step);
        }
    }

    /// <summary>How to call it from there: by its name if it is in PATH.</summary>
    private static string Atray => Programs.Find("atray") is not null ? "atray" : $"\"{Path.Combine(AppContext.BaseDirectory, "atray" + (OperatingSystem.IsWindows() ? ".exe" : "")).Replace('\\', '/')}\"";

    private void Save() => Store.Write(_file, _state, FileJson.Default.DeliveryState);
}
