using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTray.Core;

/// <summary>A question of a terminal that was told and still waits, so that it keeps its name when Agent Tray restarts.</summary>
public sealed class ToldQuestion
{
    public int Pid { get; set; }
    public DateTime Started { get; set; }
    public long At { get; set; }
    public string Print { get; set; } = "";
    /// <summary>The conversation it went to.</summary>
    public string There { get; set; } = "";
    public string Id { get; set; } = "";
    public string? OnlyNo { get; set; }
    public bool CanAllow { get; set; }
    /// <summary>What could be answered: nobody chooses what was not shown.</summary>
    public List<int> Options { get; set; } = [];
    public bool Words { get; set; }
    public int Reach { get; set; }
}

internal sealed partial class Approvals
{
    /// <summary>Nobody is to be disturbed now. When it is not so, a question goes with the answers of the agents, and not after all of them.</summary>
    internal Func<bool> Quiet { get; init; } = () => true;
    /// <summary>Who spoke in the conversation before a moment, the newest first: the program, and the project that signed it. Empty when it is not known.</summary>
    internal Func<ApprovalConfig, DateTimeOffset, List<(string Agent, string Project)>> Spoke { get; init; } = (_, _) => [];
    /// <summary>Gives a message to a question that is not of a screen, by its name. False when there is none.</summary>
    internal Func<string, Incoming, bool> Written { get; init; } = (_, _) => false;

    private bool Hurry => !Quiet();

    // ---------------------------------------------------------------- a number alone

    /// <summary>
    /// A number that quotes nothing, right after a question: it is for the question, and not for the agent of the conversation. When more than one could be meant,
    /// nothing is chosen, and the owner is asked which. Null when it is not about a question.
    /// </summary>
    private Func<Task<string>>? Alone(Incoming m, string plain, ApprovalConfig where)
    {
        if (m.For is not null || m.Quotes || m.Forwarded || m.Authority != "owner" || !Together().IsMatch(plain)) return null;
        var numbers = Digits().Matches(plain).Select(x => int.Parse(x.Value, CultureInfo.InvariantCulture)).Distinct().ToList();
        // What Agent Tray says about an answer is not something to answer.
        var spoke = Spoke(where, m.Wrote).Where(s => s.Agent != Signature || Quoted().IsMatch(s.Project)).ToList();
        if (spoke.Count == 0 || spoke[0].Agent != Signature) return null;
        var last = Quoted().Match(spoke[0].Project).Groups["id"].Value;
        List<Approval> shown;
        Approval? newest;
        lock (_lock)
        {
            // The name of a part is not the one that chooses: who saw only that did not see the options.
            Approval? Of(string project) => Quoted().Match(project) is { Success: true } p && _open.GetValueOrDefault(p.Groups["id"].Value) is { Pick: not null } a && a.Id == p.Groups["id"].Value ? a : null;
            shown = [.. spoke.Where(s => s.Agent == Signature).Select(s => Of(s.Project)).OfType<Approval>().Distinct()];
            newest = Of(spoke[0].Project);
        }
        if (newest is null) return shown.Count == 0 && Written(last, m) ? () => Task.FromResult("") : null;
        var fit = shown.Where(a => numbers.All(a.Options.ContainsKey) && (numbers.Count == 1 || a.Several)).ToList();
        if (fit is [var only] && only == newest) return () => Pick(m, newest, newest.Id, numbers.Count == 1 ? numbers[0] : -1, numbers, plain, true);
        return () =>
        {
            store.Log($"a number alone: {shown.Count} questions are open, and it fits {fit.Count}");
            var which = string.Join('\n', (fit.Count > 0 ? fit : shown).Take(8).Select(a => $"*{a.Id} {(fit.Count > 0 ? plain : string.Join(Texts.T(" or ", " ou "), a.Options.Keys.Order()))}*: {a.Who}"));
            return Task.FromResult(Texts.T($"I do not know which question *{plain}* is for, and nothing was done. Quote the question, or answer with its name:\n{which}\nIf it was for the agent, quote its message.",
                $"Não sei para qual pergunta é o *{plain}*, e nada foi feito. Cite a pergunta, ou responda com o nome dela:\n{which}\nSe era para o agente, cite a mensagem dele."));
        };
    }

    // ---------------------------------------------------------------- after a restart

    private string AskedFile => store.PathOf("asked.json");
    private List<ToldQuestion>? _before;
    private DateTime _beforeUntil;
    private string _asked = "";

    /// <summary>What was asked before Agent Tray restarted. Their names are not given to anything else.</summary>
    private List<ToldQuestion> Before()
    {
        // A terminal that is still stopped is seen in the first rounds.
        if (_before is { Count: > 0 } && DateTime.UtcNow > _beforeUntil) _before.Clear();
        if (_before is not null) return _before;
        List<ToldQuestion> all = [];
        try { all = [.. Store.Read(AskedFile, FileJson.Default.ListToldQuestion).Where(t => Named3().IsMatch(t.Id) && (t.OnlyNo is null || Named3().IsMatch(t.OnlyNo)))]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { store.LogOnce("what was asked before", e); }
        lock (_lock) foreach (var t in all) { _used.Add(t.Id); if (t.OnlyNo is { } no) _used.Add(no); }
        _beforeUntil = DateTime.UtcNow.AddMinutes(3);
        return _before = all;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[bcdfghjkmnpqrstvwxz]{3}[2-9]$")] private static partial System.Text.RegularExpressions.Regex Named3();

    /// <summary>
    /// The same question, in the same terminal, that the owner already has in that conversation. Two equal commands are told apart by when they stopped: without that, it is asked again.
    /// </summary>
    private ToldQuestion? Again(LiveSession l, string print, string there, bool runs)
    {
        var all = Before();
        var i = all.FindIndex(t => t.Pid == l.Pid && t.Started == l.Started);
        if (i < 0) return null;
        var t = all[i];
        all.RemoveAt(i); // only the first question after the restart can be that one
        return t.Print == print && t.There == there && (t.At == l.StatusAt && (t.At != 0 || !runs) || l is { Guessed: true, Cli: "claude" } && !runs) ? t : null;
    }

    /// <summary>It takes the name it had, and no more than could be answered then.</summary>
    private Approval Renamed(Approval a, ToldQuestion t)
    {
        lock (_lock)
        {
            _open.Remove(a.Id);
            foreach (var k in a.Options.Keys.Except(t.Options).ToList()) a.Options.Remove(k);
            if (!t.Words) a.Words = null;
            a.CanAllow &= t.CanAllow;
            if (a.Reach.Count != t.Reach) a.Reach = [];
            (a.Id, a.OnlyNo) = (t.Id, t.OnlyNo);
            _open[a.Id] = a;
            if (a.OnlyNo is { } no) _open[no] = a;
        }
        return a;
    }

    /// <summary>Writes what is open on the screens, when it changed.</summary>
    private void Remember(string there)
    {
        List<ToldQuestion> now;
        lock (_lock) now = [.. _stopped.Values.Where(s => s is { Open: not null, Told.Length: > 0 } && _open.ContainsKey(s.Open.Id)).Select(s => new ToldQuestion
        {
            Pid = s.Session.Pid, Started = s.Session.Started, At = s.At, Print = s.Told!, There = there, Id = s.Open!.Id, OnlyNo = s.Open.OnlyNo,
            CanAllow = s.Open.CanAllow, Options = [.. s.Open.Options.Keys.Order()], Words = s.Open.Words is not null, Reach = s.Open.Reach.Count,
        })];
        // Those of a terminal that was not looked at yet are still good.
        now.AddRange(Before());
        var text = JsonSerializer.Serialize(now, FileJson.Default.ListToldQuestion);
        if (text == _asked) return;
        try { Store.Write(AskedFile, now, FileJson.Default.ListToldQuestion); _asked = text; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.LogOnce("what was asked", e); }
    }
}

/// <summary>What the courier writes down, without its client: a number alone cannot wait for it.</summary>
internal static class CourierSaid
{
    private const int Most = 150;

    /// <summary>Who spoke in a conversation before a moment, the newest first, from the receipts of the last day.</summary>
    internal static List<(string Agent, string Project)> Before(string data, string conversation, DateTimeOffset moment)
    {
        try
        {
            var (until, since) = (moment.ToUnixTimeMilliseconds(), moment.AddDays(-1).ToUnixTimeMilliseconds());
            static long Number(string file) => long.TryParse(Path.GetFileName(file).Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            var owner = Owner(data);
            List<(long At, string Agent, string Project)> all = [];
            foreach (var file in Directory.EnumerateFiles(Path.Combine(data, "receipts"), "*.json").Where(f => Number(f) is var n && n >= since && n <= until).OrderByDescending(Number).Take(Most))
            {
                JsonObject? r;
                try { r = JsonNode.Parse(Store.ReadShared(file)) as JsonObject; }
                catch (Exception e) when (e is IOException or JsonException) { continue; }
                string? Get(string n) => r?[n] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (Get("state") != "sent" || (Get("to") ?? owner) != conversation) continue;
                // It counts from when it left, and not from when it was asked: it may have waited in the queue.
                if (r!["triedAt"] is not JsonValue at || !at.TryGetValue<long>(out var sent) || sent > until) continue;
                all.Add((sent, Get("agent") ?? "", Get("project") ?? ""));
            }
            return [.. all.OrderByDescending(x => x.At).Select(x => (x.Agent, x.Project))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string Owner(string data)
    {
        try { return JsonNode.Parse(Store.ReadShared(Path.Combine(data, "contacts.json")))?["owner_alias"]?.GetValue<string>() ?? "owner"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return "owner"; }
    }

    /// <summary>Whether these are the hours without notices, by the settings of the courier. When they cannot be read, they are.</summary>
    internal static bool Quiet(string data, TimeSpan now)
    {
        try
        {
            var file = Path.Combine(data, "config.json");
            var config = File.Exists(file) ? JsonNode.Parse(Store.ReadShared(file), null, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject : [];
            if (config is null) return true;
            if (config.TryGetPropertyValue("quietHours", out var hours) && hours is null) return false;
            static TimeSpan? Of(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && TimeSpan.TryParseExact(s, @"hh\:mm", CultureInfo.InvariantCulture, out var t) ? t : null;
            var (start, end) = (Of((hours as JsonObject)?["start"]) ?? new(22, 0, 0), Of((hours as JsonObject)?["end"]) ?? new(7, 0, 0));
            return start <= end ? now >= start && now < end : now >= start || now < end;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return true; }
    }
}
