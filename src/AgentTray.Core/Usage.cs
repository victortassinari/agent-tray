using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>One answer of a model, with what its CLI says about it. Null is what the CLI does not say.</summary>
/// <param name="Input">What was sent and did not come from the cache.</param>
/// <param name="Output">All that the model wrote, its reasoning too.</param>
/// <param name="Seconds">From the request to the end of the answer, the wait for the first word too.</param>
/// <param name="Whole">The seconds are of a whole turn, with the time of its tools: the model is at least that fast.</param>
public sealed record ModelAnswer(DateTimeOffset At, string? Model, string? Effort, long Input, long CacheRead, long CacheWrite, long Output, long? Reasoning, double? Seconds, bool Whole = false);

/// <summary>A conversation with a CLI, and whose it is.</summary>
/// <param name="Who">As "agent:id" or "terminal:id".</param>
/// <param name="Conversation">The one of WhatsApp or Telegram it answers, when it is known.</param>
/// <param name="Folder">Where its CLI keeps its things, when it is not the usual folder.</param>
/// <param name="Routine">The id of the scheduled task that it is of.</param>
public sealed record UsageSource(string Who, string Name, string? Conversation, string Cli, string Session, string? Account, string? Folder, string? Routine = null);

/// <summary>A line of the history: the answers of one hour that have everything else in common.</summary>
public sealed class Spent
{
    /// <summary>Of the last of them.</summary>
    public DateTimeOffset At { get; set; }
    public string Who { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Conversation { get; set; }
    public string Cli { get; set; } = "";
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? Account { get; set; }
    public string? Session { get; set; }
    public string? Routine { get; set; }
    public int Answers { get; set; }
    public long Input { get; set; }
    public long CacheRead { get; set; }
    public long CacheWrite { get; set; }
    public long Output { get; set; }
    public long? Reasoning { get; set; }
    /// <summary>How long the answers took that have a time, and what was written in them: one by the other is the speed.</summary>
    public double? Seconds { get; set; }
    public long? TimedOutput { get; set; }
    public bool? Whole { get; set; }
}

/// <summary>How far a record was read.</summary>
public sealed class UsagePlace
{
    public long At { get; set; }
    public DateTimeOffset? Asked { get; set; }
    public string? Effort { get; set; }
    /// <summary>The last answers that were counted: one may come in several lines, with the ones of its tools in the middle.</summary>
    public List<string> Ids { get; set; } = [];
}

public sealed class UsageMark
{
    public UsageSource? Source { get; set; }
    public string? File { get; set; }
    /// <summary>Of the conversation, as "", and of the ones it started.</summary>
    public Dictionary<string, UsagePlace> Parts { get; set; } = [];
    /// <summary>Nobody has it any more, and it was read to the end.</summary>
    public bool Done { get; set; }
}

public sealed class UsageView
{
    /// <summary>What these numbers are of, in the order that was asked. Null when it is not known.</summary>
    public List<string?> Of { get; set; } = [];
    public int Answers { get; set; }
    public long Input { get; set; }
    public long CacheRead { get; set; }
    public long CacheWrite { get; set; }
    public long Output { get; set; }
    public long? Reasoning { get; set; }
    /// <summary>Tokens written in a second. Null when the CLI gives no time.</summary>
    public double? Speed { get; set; }
    /// <summary>Some of the time was of tools, so the model is faster than that.</summary>
    public bool AtLeast { get; set; }
}

/// <summary>
/// What each agent and terminal spent, in usage/year-month.jsonl. It comes from the record that the CLI itself keeps of a conversation, and for the ones
/// that write no numbers there, from what they say while they work for an agent. Only numbers and names are kept, never what was said.
/// </summary>
public sealed class Usage(Store store)
{
    internal const string Computer = "this computer", Another = "another agent", Scheduled = "schedule";
    public static readonly string[] Keys = ["who", "conversation", "model", "cli", "account", "effort", "routine", "day", "month"];

    private readonly Lock _lock = new();
    private readonly List<string> _held = []; // twice when a run begins before the other is counted
    private Dictionary<string, UsageMark>? _marks;
    /// <summary>Where the CLIs keep their things; only the tests change it.</summary>
    internal string? Home { get; set; }
    private string MarksFile => store.PathOf("usage", "read.json");

    // ---------------------------------------------------------------- what is kept

    /// <summary>While a run goes on, only it reads its conversation: it knows who asked.</summary>
    internal void Hold(string session) { lock (_held) _held.Add(session); }
    internal void Release(string session) { lock (_held) _held.Remove(session); }
    private bool Held(string session) { lock (_held) return _held.Contains(session); }

    /// <summary>Reads what is new in all of them, and the end of the ones that are no longer there.</summary>
    internal void Sweep(IReadOnlyCollection<UsageSource> all)
    {
        foreach (var s in all.DistinctBy(s => s.Session).Where(s => !Held(s.Session))) Take(s);
        List<UsageSource> left;
        lock (_lock) left = [.. Marks().Where(m => !m.Value.Done && m.Value.Source is not null && !all.Any(s => s.Session == m.Key) && !Held(m.Key)).Select(m => m.Value.Source!)];
        foreach (var s in left) Take(s, settle: true, done: true);
    }

    /// <summary>Counts what is new in a conversation. What came after <paramref name="since"/> was asked in <paramref name="asked"/>.</summary>
    /// <param name="settle">Its turn is over, so its last answer is complete.</param>
    internal void Take(UsageSource s, string? asked = null, DateTimeOffset? since = null, bool settle = false, bool done = false)
    {
        if (!Conversations.IsId(s.Session) || s.Cli is not ("claude" or "codex" or "qwen" or "opencode")) return;
        lock (_lock)
            try
            {
                var known = Marks().GetValueOrDefault(s.Session);
                var mark = known ?? new();
                var changed = mark.Source != s || mark.Done != done;
                (mark.Source, mark.Done) = (s, done);
                var got = new List<ModelAnswer>();
                changed |= s.Cli == "opencode" ? OpenCode(s, mark, got) : Files(s, mark, settle, got);
                if (!changed || known is null && mark.Parts.Count == 0) return;
                Append(got.Select(a => (s with { Conversation = since is { } t && a.At >= t ? asked : s.Conversation }, a)));
                Marks()[s.Session] = mark;
                Directory.CreateDirectory(store.PathOf("usage"));
                Store.Write(MarksFile, Marks(), FileJson.Default.DictionaryStringUsageMark);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                _marks = null; // as on disk: what was not written down is read again
                store.LogOnce("usage", e);
            }
    }

    /// <summary>For a CLI that keeps no numbers: what it said while it worked.</summary>
    internal void Add(UsageSource s, ModelAnswer a)
    {
        lock (_lock)
            try { Append([(s, a)]); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.LogOnce("usage", e); }
    }

    private Dictionary<string, UsageMark> Marks() => _marks ??= Store.Read(MarksFile, FileJson.Default.DictionaryStringUsageMark);

    private void Append(IEnumerable<(UsageSource Source, ModelAnswer Answer)> all)
    {
        var lines = all.Where(x => x.Answer.Input + x.Answer.CacheRead + x.Answer.CacheWrite + x.Answer.Output > 0)
            .Select(x => (x.Source, x.Answer, Account: AccountOf(x.Source, x.Answer.At), At: x.Answer.At.ToLocalTime()))
            .GroupBy(x => (x.Source, x.Account, x.Answer.Model, x.Answer.Effort, x.Answer.Whole, Hour: new DateTime(x.At.Year, x.At.Month, x.At.Day, x.At.Hour, 0, 0)))
            .Select(g =>
            {
                var timed = g.Where(x => x.Answer.Seconds is not null).ToList();
                var (s, a) = (g.Key.Source, g.Select(x => x.Answer).ToList());
                return new Spent
                {
                    At = g.Max(x => x.At), Who = s.Who, Name = s.Name, Conversation = s.Conversation, Cli = s.Cli, Model = g.Key.Model, Effort = g.Key.Effort, Account = g.Key.Account, Session = s.Session, Routine = s.Routine,
                    Answers = a.Count, Input = a.Sum(x => x.Input), CacheRead = a.Sum(x => x.CacheRead), CacheWrite = a.Sum(x => x.CacheWrite), Output = a.Sum(x => x.Output),
                    Reasoning = a.Any(x => x.Reasoning is not null) ? a.Sum(x => x.Reasoning ?? 0) : null,
                    Seconds = timed.Count > 0 ? Math.Round(timed.Sum(x => x.Answer.Seconds!.Value), 2) : null, TimedOutput = timed.Count > 0 ? timed.Sum(x => x.Answer.Output) : null, Whole = g.Key.Whole ? true : null,
                };
            }).ToList();
        if (lines.Count == 0) return;
        Directory.CreateDirectory(store.PathOf("usage"));
        foreach (var month in lines.GroupBy(l => $"{l.At:yyyy-MM}"))
            File.AppendAllText(store.PathOf("usage", month.Key + ".jsonl"), string.Concat(month.Select(l => JsonSerializer.Serialize(l, WireJson.Default.Spent) + "\n")));
    }

    private string? AccountOf(UsageSource s, DateTimeOffset at) => s.Cli switch
    {
        "codex" => CodexAccounts.Of(s.Folder, Home),
        "claude" => s.Account is { Length: > 0 } a ? Accounts.NameOf(a, Home) : Accounts.InUse(at, Home),
        _ => s.Account is { Length: > 0 } a ? a : null,
    };

    // ---------------------------------------------------------------- what the CLIs write

    private bool Files(UsageSource s, UsageMark mark, bool settle, List<ModelAnswer> got)
    {
        var answers = new Answers(Home);
        if (mark.File is null || !File.Exists(mark.File)) mark.File = answers.FileOf(s.Cli, s.Session, s.Folder);
        if (mark.File is not { } main) return false;
        List<(string Part, string File, string Session)> files = [("", main, s.Session)];
        if (s.Cli == "claude" && Path.Combine(Path.GetDirectoryName(main)!, s.Session, "subagents") is var helpers && Directory.Exists(helpers))
            files.AddRange(Directory.EnumerateFiles(helpers, "*.jsonl", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(helpers, f), f, s.Session)));
        if (s.Cli == "codex") files.AddRange(answers.StartedByCodex(s.Session, s.Folder).Select(c => (c, answers.FileOf("codex", c, s.Folder)!, c)).Where(c => c.Item2 is not null));
        var changed = false;
        foreach (var (part, file, session) in files)
        {
            if (!mark.Parts.TryGetValue(part, out var place)) place = new();
            if (!Read(s.Cli, file, session, place, settle, got)) continue;
            mark.Parts[part] = place;
            changed = true;
        }
        return changed;
    }

    /// <summary>An answer being read, that may go on in other lines.</summary>
    private sealed record Open(string Id, long Start, DateTimeOffset? Asked, ModelAnswer Answer);

    internal static bool Read(string cli, string file, string session, UsagePlace place, bool settle, List<ModelAnswer> got)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length == place.At) return false;
        if (s.Length < place.At) { place.At = s.Length; return true; } // written again from the beginning: better without a part than twice
        var began = place.At;
        Open? open = null;
        void Close()
        {
            if (open is null) return;
            var time = open.Asked is { } asked ? (open.Answer.At - asked).TotalSeconds : 0;
            got.Add(open.Answer with { Seconds = time is > 0 and < 1800 ? time : null }); // longer than that, the computer slept or someone was asked
            if (place.Asked is null || place.Asked < open.Answer.At) place.Asked = open.Answer.At;
            place.Ids.Add(open.Id);
            if (place.Ids.Count > 8) place.Ids.RemoveAt(0);
            open = null;
        }
        void Line(ReadOnlyMemory<byte> line, long start)
        {
            if (line.Length < 2 || line.Span[0] != '{' || !Matters(cli, line.Span)) return;
            try
            {
                using var j = JsonDocument.Parse(line);
                var e = j.RootElement;
                if (e.TryGetProperty("forkedFrom", out _) || When(e) is not { } at) return; // a copy of what was said in another conversation
                if (Answer(cli, e, at, session, place) is not var (id, answer)) { if (Asks(cli, e)) place.Asked = at; return; }
                if (place.Ids.Contains(id)) return;
                if (open?.Id != id) { Close(); open = new(id, start, place.Asked, answer); } else open = open with { Answer = answer };
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { /* not a line we know */ }
        }
        s.Position = place.At;
        var buffer = new byte[1 << 20];
        for (var have = 0; ;)
        {
            if (have == buffer.Length) Array.Resize(ref buffer, have * 2);
            var n = s.Read(buffer, have, buffer.Length - have);
            if (n == 0) break;
            var (from, look) = (0, have);
            have += n;
            for (int i; (i = buffer.AsSpan(look, have - look).IndexOf((byte)'\n')) >= 0; look = from)
            {
                Line(buffer.AsMemory(from, look + i - from), place.At + from);
                from = look + i + 1;
            }
            Buffer.BlockCopy(buffer, from, buffer, 0, have -= from);
            place.At += from;
        }
        // Its other lines may still come.
        if (open is not null && !settle && DateTimeOffset.Now - open.Answer.At < TimeSpan.FromMinutes(1)) (place.At, place.Asked) = (open.Start, open.Asked); else Close();
        return place.At != began;
    }

    private static bool Matters(string cli, ReadOnlySpan<byte> line) => cli == "codex"
        ? line.IndexOf("\"token_usage_record\""u8) >= 0 || line.IndexOf("\"turn_context\""u8) >= 0 || line.IndexOf("\"response_item\""u8) >= 0
        : line.IndexOf("\"assistant\""u8) >= 0 || line.IndexOf("\"user\""u8) >= 0 || line.IndexOf("\"tool_result\""u8) >= 0;

    private static DateTimeOffset? When(JsonElement e) => e.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.String && t.TryGetDateTimeOffset(out var at) ? at : null;

    /// <summary>The model works from here on.</summary>
    private static bool Asks(string cli, JsonElement e) => cli == "codex"
        ? Answers.Str(e, "type") == "response_item" && (Answers.Str(e, "payload", "type")?.EndsWith("_output") == true || Answers.Str(e, "payload", "role") == "user")
        : Answers.Str(e, "type") is "user" or "tool_result";

    private static (string Id, ModelAnswer Answer)? Answer(string cli, JsonElement e, DateTimeOffset at, string session, UsagePlace place)
    {
        switch (cli)
        {
            case "claude" when Answers.Str(e, "type") == "assistant" && e.TryGetProperty("message", out var m) && m.TryGetProperty("usage", out var u) && Answers.Str(m, "id") is { } id:
                return (id, new(at, Answers.Str(m, "model"), Answers.Str(e, "effort"), Number(u, "input_tokens") ?? 0, Number(u, "cache_read_input_tokens") ?? 0, Number(u, "cache_creation_input_tokens") ?? 0, Number(u, "output_tokens") ?? 0,
                    u.TryGetProperty("output_tokens_details", out var d) ? Number(d, "thinking_tokens") : null, null));
            case "qwen" when Answers.Str(e, "type") == "assistant" && e.TryGetProperty("usageMetadata", out var u) && Answers.Str(e, "uuid") is { } id:
                var cached = Number(u, "cachedContentTokenCount") ?? 0;
                return (id, new(at, Answers.Str(e, "model"), null, Math.Max(0, (Number(u, "promptTokenCount") ?? 0) - cached), cached, 0, Number(u, "candidatesTokenCount") ?? 0, Number(u, "thoughtsTokenCount"), null));
            case "codex" when Answers.Str(e, "type") == "turn_context":
                place.Effort = Answers.Str(e, "payload", "effort");
                return null;
            case "codex" when Answers.Str(e, "type") == "token_usage_record" && e.GetProperty("payload") is var p && Answers.Str(p, "thread_id") == session && p.TryGetProperty("usage", out var u) && Answers.Str(p, "response_id") is { } id:
                var (read, write) = (Number(u, "cached_input_tokens") ?? 0, Number(u, "cache_write_input_tokens") ?? 0);
                return (id, new(at, Answers.Str(p, "model"), place.Effort, Math.Max(0, (Number(u, "input_tokens") ?? 0) - read - write), read, write, Number(u, "output_tokens") ?? 0, Number(u, "reasoning_output_tokens"), null));
            default: return null;
        }
    }

    internal static long? Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private bool OpenCode(UsageSource s, UsageMark mark, List<ModelAnswer> got)
    {
        var file = new Answers(Home).OpenCodeFile;
        if (!File.Exists(file)) return false;
        var changed = false;
        foreach (var id in (Sqlite.Read(file, $"select id from session_v2 where parent_id = '{s.Session}'") ?? []).Select(r => r[0]).Where(Conversations.IsId).Prepend(s.Session))
        {
            var part = id == s.Session ? "" : id;
            if (!mark.Parts.TryGetValue(part, out var place)) place = new();
            string[] fields = ["time.created", "time.completed", "model.providerID", "model.id", "model.variant", "tokens.input", "tokens.cache.read", "tokens.cache.write", "tokens.output", "tokens.reasoning"];
            var rows = Sqlite.Read(file, $"select seq, {string.Join(", ", fields.Select(f => $"json_extract(data, '$.{f}')"))} from session_message where session_id = '{id}' and seq > {place.At} and type = 'assistant' order by seq");
            foreach (var r in rows ?? [])
            {
                long N(int i) => long.TryParse(r[i], out var n) ? n : 0;
                var (from, to) = (N(1), N(2));
                // It is being written. One that was cut is never completed.
                if (to == 0 && DateTimeOffset.Now.ToUnixTimeMilliseconds() - from < 3_600_000) break;
                (place.At, mark.Parts[part], changed) = (N(0), place, true);
                if (to == 0) continue;
                // Here the reasoning is not in the output.
                got.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(to), r[3].Length > 0 ? $"{r[3]}/{r[4]}" : r[4], r[5] is { Length: > 0 } and not "default" ? r[5] : null, N(6), N(7), N(8), N(9) + N(10), r[10].Length > 0 ? N(10) : null, from > 0 && to > from ? (to - from) / 1000.0 : null));
            }
        }
        return changed;
    }

    // ---------------------------------------------------------------- what is asked about it

    public static string[] By(string? words) => (words ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A day, or how many of them with today. Nothing: 7.</summary>
    public static DateTime Since(string? words) => words is not { Length: > 0 } ? DateTime.Today.AddDays(-6) : int.TryParse(words, out var days) && days is > 0 and < 36500 ? DateTime.Today.AddDays(1 - days)
        : DateTime.TryParseExact(words, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : throw new ArgumentException($"Write a day as 2027-01-31, or how many days: {words}");

    /// <summary>What a terminal spent today, as the limits count it: what came from the cache is left out.</summary>
    internal long Today(string who)
    {
        var all = 0L;
        lock (_lock)
            if (store.PathOf("usage", $"{DateTime.Today:yyyy-MM}.jsonl") is var file && File.Exists(file))
                foreach (var line in Store.ReadShared(file).Split('\n').Where(l => l.Contains(who)))
                    try { if (JsonSerializer.Deserialize(line.Trim('\0'), WireJson.Default.Spent) is { Routine: null } s && s.Who == who && s.At.LocalDateTime >= DateTime.Today) all += s.Input + s.CacheWrite + s.Output; } catch (JsonException) { /* cut by a crash */ }
        return all;
    }

    /// <summary>The sums since a day, for each value of <paramref name="by"/>, which are of <see cref="Keys"/>. The ones of more tokens first, and days in order.</summary>
    public List<UsageView> Of(IReadOnlyList<string> by, DateTime since, Func<string, bool>? of = null)
    {
        if (by.FirstOrDefault(b => !Keys.Contains(b)) is { } odd) throw new ArgumentException($"There is no {odd} in what was spent. Use: {string.Join(", ", Keys)}.");
        if (by.Count == 0) by = ["who"];
        var all = new List<Spent>();
        lock (_lock)
            if (Directory.Exists(store.PathOf("usage")))
                foreach (var file in Directory.EnumerateFiles(store.PathOf("usage"), "*.jsonl").Where(f => string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), $"{since:yyyy-MM}") >= 0).Order())
                    foreach (var line in Store.ReadShared(file).Split('\n').Select(l => l.Trim('\0')))
                        try { if (line.Length > 1 && JsonSerializer.Deserialize(line, WireJson.Default.Spent) is { } s && s.At.LocalDateTime >= since && (of is null || of(s.Who))) all.Add(s); } catch (JsonException) { /* cut by a crash */ }
        var names = all.GroupBy(s => s.Who).ToDictionary(g => g.Key, g => g.Last().Name is var n && g.Key.StartsWith("terminal:") ? $"{n} ({g.Key["terminal:".Length..]})" : n);
        string? Value(Spent s, string key) => key switch
        {
            "who" => names[s.Who], "conversation" => s.Conversation, "model" => s.Model, "cli" => s.Cli, "account" => s.Account, "effort" => s.Effort, "routine" => s.Routine,
            "day" => $"{s.At.LocalDateTime:yyyy-MM-dd}", _ => $"{s.At.LocalDateTime:yyyy-MM}",
        };
        var rows = all.GroupBy(s => string.Join('\n', by.Select(b => Value(s, b)))).Select(g =>
        {
            var seconds = g.Sum(s => s.Seconds ?? 0);
            return new UsageView
            {
                Of = [.. by.Select(b => Value(g.First(), b))], Answers = g.Sum(s => s.Answers), Input = g.Sum(s => s.Input), CacheRead = g.Sum(s => s.CacheRead), CacheWrite = g.Sum(s => s.CacheWrite), Output = g.Sum(s => s.Output),
                Reasoning = g.Any(s => s.Reasoning is not null) ? g.Sum(s => s.Reasoning ?? 0) : null,
                Speed = seconds > 0 ? Math.Round(g.Sum(s => s.TimedOutput ?? 0) / seconds, 1) : null, AtLeast = g.Any(s => s.Whole == true),
            };
        });
        var ordered = by[0] is "day" or "month" ? rows.OrderBy(r => r.Of[0], StringComparer.Ordinal) : rows.OrderBy(_ => 0);
        return [.. ordered.ThenByDescending(r => r.Input + r.CacheRead + r.CacheWrite + r.Output)];
    }
}
