using System.Text.Json;

namespace AgentTray.Core;

/// <summary>One step of a message, from the moment it arrived until its answer.</summary>
public sealed class Step
{
    public DateTimeOffset At { get; set; }
    /// <summary>The id of the message in the courier.</summary>
    public string Id { get; set; } = "";
    /// <summary>Route, as account/conversation. Empty for the own conversation of an agent.</summary>
    public string From { get; set; } = "";
    /// <summary>
    /// received; routed, to who answers there, when it calls another name; queued, for an agent or a terminal; delivered to it; read by it; answered, accepted when the courier has the answer and did not say that it went out, or closed when it chose not to answer; repeated, retried and
    /// reminded on the way; waiting, for an agent that cannot work; dropped, before anyone had it, or failed, after; told, when the conversation heard about that, or untold.
    /// </summary>
    public string What { get; set; } = "";
    public string? Who { get; set; }
    public string? Why { get; set; }
}

/// <summary>What happened to each message of a conversation, one line of JSON for each step, in messages.jsonl. Never what the message says.</summary>
public sealed class Trail(Store store)
{
    private readonly Lock _lock = new();
    private readonly Queue<string> _arrived = [];
    private string FileName => store.PathOf("messages.jsonl");

    internal void Put(string id, string from, string what, string? who = null, string? why = null)
    {
        if (id.Length == 0) return;
        var line = JsonSerializer.Serialize(new Step { At = DateTimeOffset.Now, Id = id, From = from, What = what, Who = who, Why = why }, WireJson.Default.Step) + "\n";
        lock (_lock)
            try
            {
                // Two listeners may hear the same message: the one of the account, and the one of the agent.
                if (what == "received")
                {
                    if (_arrived.Contains(id)) return;
                    _arrived.Enqueue(id);
                    if (_arrived.Count > 200) _arrived.Dequeue();
                }
                if (File.Exists(FileName) && new FileInfo(FileName).Length > 4_000_000) File.Move(FileName, FileName + ".old", true);
                File.AppendAllText(FileName, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the record never stops the work */ }
    }

    internal void Put(QueuedMessage m, string what, string? who = null, string? why = null) => Put(m.Id, m.From, what, who, why);

    private List<Step> All()
    {
        var all = new List<Step>();
        lock (_lock)
            foreach (var file in new[] { FileName + ".old", FileName }.Where(File.Exists))
                foreach (var line in Store.ReadShared(file).Split('\n').Select(l => l.Trim('\0'))) // a power cut may leave zeros in the middle
                    try { if (line.Length > 1 && JsonSerializer.Deserialize(line, WireJson.Default.Step) is { } s) all.Add(s); } catch (JsonException) { /* cut by a crash */ }
        return all;
    }

    /// <summary>Every step after this moment, in order.</summary>
    internal List<Step> Since(DateTimeOffset from) => [.. All().Where(s => s.At > from)];

    /// <summary>The steps of the last messages, together, the oldest message first. <paramref name="about"/> is an id or a part of the conversation.</summary>
    /// <param name="of">Only the messages where everyone that took part is one of these, if it is said.</param>
    internal List<Step> Last(string? about, int messages, Func<string, bool>? of = null)
    {
        var all = All();
        return [.. all.GroupBy(s => s.Id).Where(g => about is not { Length: > 0 } || g.Key == about || g.Any(s => s.From.Contains(about, StringComparison.OrdinalIgnoreCase))).Where(g => of is null || g.Any(s => s.Who is not null) && g.All(s => s.Who is null or "another program" || of(s.Who))).TakeLast(messages).SelectMany(g => g)];
    }
}
