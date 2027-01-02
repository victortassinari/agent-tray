using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Something that an agent or a terminal does by itself: at a time of the day, or every so many minutes.</summary>
public sealed class ScheduledTask
{
    public string Id { get; set; } = "";
    /// <summary>The id of an agent, or terminal:id.</summary>
    public string Agent { get; set; } = "";
    /// <summary>As 08:00, in the time of the computer. Empty for one that repeats.</summary>
    public string At { get; set; } = "";
    /// <summary>0 is Sunday.</summary>
    public List<int> Days { get; set; } = [];
    public string Text { get; set; } = "";
    /// <summary>Where the answer goes. Null: the conversation of the approvals.</summary>
    public string? Conversation { get; set; }
    public DateTime Made { get; set; }
    /// <summary>The last day that was taken care of: done, or left out.</summary>
    public DateOnly? Last { get; set; }

    /// <summary>In minutes, for one that repeats.</summary>
    public int? Every { get; set; }
    /// <summary>The part of the day when it repeats. Null: all of it.</summary>
    public string? From { get; set; }
    public string? To { get; set; }
    /// <summary>What it runs with, when it is not what the agent or the terminal has.</summary>
    public string? Cli { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    /// <summary>A program that runs first: when it ends with 0, no model is woken.</summary>
    public string? Check { get; set; }
    /// <summary>Of the file of the check, as it was when someone said yes to it.</summary>
    public string? Seal { get; set; }
    /// <summary>Who made it, as agent:id or terminal:id, and what it could do then. Null: the owner.</summary>
    public string? By { get; set; }
    public string? ByName { get; set; }
    public string? Permission { get; set; }
    /// <summary>Who turned it off: owner, agent:id, terminal:id, or check when its file changed. Null: it is on.</summary>
    public string? Off { get; set; }
    /// <summary>Tokens for a day, about. 0: no limit of its own.</summary>
    public long Limit { get; set; }
    public DateOnly Day { get; set; }
    public long Used { get; set; }
    /// <summary>The last turn that was taken care of, when that was, and how it ended.</summary>
    public DateTime? Slot { get; set; }
    public DateTime? Ran { get; set; }
    public string? Outcome { get; set; }
    /// <summary>What it said last, so as not to say it again.</summary>
    public string? Said { get; set; }
    public DateTime? SaidAt { get; set; }
    public bool Failing { get; set; }
    /// <summary>The day when the owner heard that it does not run.</summary>
    public DateOnly? Told { get; set; }
    /// <summary>What its terminal had spent before this run, and when the run ended.</summary>
    public long? Before { get; set; }
    public DateTime? Ended { get; set; }
}

public sealed class AgendaState
{
    public List<ScheduledTask> Items { get; set; } = [];
    /// <summary>What did not run at its time, and why, until the next summary says it.</summary>
    public List<string> Missed { get; set; } = [];
    /// <summary>What routines said and did not go out yet.</summary>
    public List<Outgoing> Out { get; set; } = [];
    /// <summary>What was spent today by the routines that are no longer here, for who made them.</summary>
    public DateOnly GoneDay { get; set; }
    public Dictionary<string, long> Gone { get; set; } = [];
    /// <summary>The programs that run now for routines, and when each began.</summary>
    public Dictionary<int, DateTime> Pids { get; set; } = [];
    /// <summary>The time of the summary that <see cref="SummaryDay"/> is about.</summary>
    public string SummaryFor { get; set; } = "";
    public DateOnly? SummaryDay { get; set; }
    /// <summary>What happened until here was already told.</summary>
    public DateTimeOffset? Told { get; set; }
}

/// <summary>
/// The tasks with a time, and the summary of the day. One that passed while the computer was off is done if it is not more than some hours late; otherwise it is left
/// out, and the summary says so. It is never done twice for the same day.
/// </summary>
internal sealed partial class Agenda
{
    /// <summary>How late one still makes sense.</summary>
    internal static readonly TimeSpan Late = TimeSpan.FromHours(3);
    private const int Most = 50, Longest = 4000;

    private readonly Store _store;
    private readonly string _file;
    private readonly AgendaState _state;
    private readonly Lock _lock = new();

    /// <summary>Gives it to the agent. What is returned says why it could not be done.</summary>
    internal required Func<string, QueuedMessage, string?> Ask { get; init; }
    /// <summary>Where the answers go when the task does not say.</summary>
    internal required Func<string?> Place { get; init; }
    /// <summary>The time of the summary, or empty.</summary>
    internal Func<string> SummaryAt { get; init; } = () => "";
    /// <summary>Whether the agent is there and can be read.</summary>
    internal Func<string, bool> Ready { get; init; } = _ => true;
    /// <summary>Sends the summary. It throws when it is worth trying again.</summary>
    internal Func<string, Task> Send { get; init; } = _ => Task.CompletedTask;
    /// <summary>How many wait for the owner now, and what each agent spent today.</summary>
    internal Func<int> Open { get; init; } = () => 0;
    internal Func<List<(string Name, long Tokens)>> Spent { get; init; } = () => [];
    internal Func<string, string> NameOf { get; init; } = id => id;

    public Agenda(Store store)
    {
        (_store, _file) = (store, store.PathOf("agenda.json"));
        _state = Store.Read(_file, FileJson.Default.AgendaState);
    }

    internal List<ScheduledTask> Items { get { lock (_lock) return [.. _state.Items]; } }
    private void Save() => Store.Write(_file, _state, FileJson.Default.AgendaState);

    // ---------------------------------------------------------------- what the owner writes

    [GeneratedRegex(@"^([01]?\d|2[0-3])[:h]([0-5]\d)$", RegexOptions.IgnoreCase)] private static partial Regex Clock();

    /// <summary>As 08:00. Null when it is not a time.</summary>
    internal static string? Time(string text) => Clock().Match(text.Trim()) is { Success: true } m ? $"{int.Parse(m.Groups[1].Value):00}:{m.Groups[2].Value}" : null;

    private static readonly string[][] Names = [["sun", "sunday", "dom", "domingo"], ["mon", "monday", "seg", "segunda"], ["tue", "tuesday", "ter", "terca"], ["wed", "wednesday", "qua", "quarta"],
        ["thu", "thursday", "qui", "quinta"], ["fri", "friday", "sex", "sexta"], ["sat", "saturday", "sab", "sabado"]];

    /// <summary>daily, weekdays, or a list as mon,wed,fri; also in Portuguese. Null when it is none of these.</summary>
    internal static List<int>? DaysOf(string text)
    {
        var word = Store.Slug(text.Replace(",", "-"));
        if (word is "daily" or "diario" or "todos" or "every-day" or "todo-dia") return [0, 1, 2, 3, 4, 5, 6];
        if (word is "weekdays" or "uteis" or "dias-uteis") return [1, 2, 3, 4, 5];
        var days = word.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(d => Array.FindIndex(Names, n => n.Contains(d))).ToList();
        return days.Count == 0 || days.Contains(-1) ? null : [.. days.Distinct().Order()];
    }

    internal static string When(ScheduledTask t) => t.Every is { } every ? $"{Often(every)}, {DaysIn(t)}{(t.From is null ? "" : Texts.T($", from {t.From} to {t.To}", $", das {t.From} às {t.To}"))}"
        : DaysIn(t) + Texts.T(" at ", " às ") + t.At;
    private static string DaysIn(ScheduledTask t) => t.Days.Count == 7 ? Texts.T("every day", "todo dia") : t.Days.SequenceEqual([1, 2, 3, 4, 5]) ? Texts.T("on weekdays", "em dias úteis")
        : string.Join(", ", t.Days.Select(d => Texts.T(Names[d][0], Names[d][2])));

    internal ScheduledTask Add(string agent, string at, string days, string text, string? conversation, DateTime now) =>
        Add(new() { Agent = agent, At = at, Text = text, Conversation = string.IsNullOrWhiteSpace(conversation) ? null : conversation.Trim() }, days, now);

    internal ScheduledTask Add(ScheduledTask t, string days, DateTime now)
    {
        (t.Id, t.Made, t.Text) = (Store.NewId(), now, t.Text.Trim());
        t.Days = DaysOf(days) ?? throw new ArgumentException($"Use daily, weekdays or days as mon,wed,fri: {days}");
        Weigh(t, now);
        if (t.Text.Length is 0 or > Longest) throw new ArgumentException($"Say what to do, in up to {Longest} characters.");
        if ((t.Conversation ?? Place()) is not { Length: > 0 }) throw new ArgumentException("There is nowhere to send the answer: choose the conversation of the approvals in the settings, or one for this task.");
        lock (_lock)
        {
            if (_state.Items.Count >= Most) throw new ArgumentException($"There are already {Most}. Take one away first.");
            _state.Items.Add(t);
            try { Save(); } catch { _state.Items.Remove(t); throw; }
        }
        return t;
    }

    internal ScheduledTask Remove(string id)
    {
        lock (_lock)
        {
            var i = _state.Items.FindIndex(t => t.Id == id);
            if (i < 0) throw new ArgumentException($"There is no scheduled task {id}.");
            var t = _state.Items[i];
            _state.Items.RemoveAt(i);
            Left(t);
            try { Save(); } catch { _state.Items.Insert(i, t); throw; }
            return t;
        }
    }

    internal string Listed(List<ScheduledTask>? some = null)
    {
        var all = some ?? Items;
        return all.Count == 0 ? Texts.T("Nothing is scheduled.", "Nada está agendado.")
            : string.Join('\n', all.OrderBy(t => t.At).Select(t => $"{(t.Off is not null ? "⏸️" : t.Every is null ? "🗓️" : "🔁")} {t.Id}: {NameOf(t.Agent)}, {When(t)}{(t.Conversation is { } c ? $" → {c}" : "")}{More(t)}\n   {Agent.Short(t.Text.ReplaceLineEndings(" "), 160)}"));
    }

    private static string More(ScheduledTask t)
    {
        var used = t.Day == DateOnly.FromDateTime(DateTime.Now) ? t.Used : 0;
        var all = new[]
        {
            string.Join(' ', new[] { t.Cli, t.Model, t.Effort }.OfType<string>()), t.Check is { } file ? Texts.T("check ", "checagem ") + Path.GetFileName(file) : "",
            t.Limit > 0 ? Texts.T($"{Count(used)} of {Count(t.Limit)} tokens today", $"{Count(used)} de {Count(t.Limit)} tokens hoje") : used > 0 ? Texts.T($"{Count(used)} tokens today", $"{Count(used)} tokens hoje") : "",
            t.By is not null ? Texts.T($"made by {t.ByName}", $"criada por {t.ByName}") : "", t.Off is not null ? Texts.T("OFF", "DESLIGADA") : "",
            t.Outcome is { Length: > 0 } how ? $"{t.Ran:dd/MM HH:mm}: {Agent.Short(how, 80)}" : "",
        }.Where(x => x.Length > 0).ToList();
        return all.Count == 0 ? "" : " · " + string.Join(" · ", all);
    }

    // ---------------------------------------------------------------- the time

    /// <summary>The day whose time came and that nobody took care of yet. The oldest first, of the last week: what was missed is told.</summary>
    internal static DateTime? Due(string at, List<int> days, DateTime made, DateOnly? last, DateTime now)
    {
        if (Time(at) is not { } time) return null;
        var today = DateOnly.FromDateTime(now);
        if (last > today) last = today.AddDays(-1); // the clock was ahead when it ran
        for (var day = today.AddDays(-7); day <= today; day = day.AddDays(1))
        {
            var slot = day.ToDateTime(TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture));
            if (last >= day || !days.Contains((int)day.DayOfWeek) || slot < made || slot > now) continue;
            return slot;
        }
        return null;
    }

    internal const string From = "schedule/";

    /// <summary>Called every few seconds.</summary>
    internal async Task Tick(DateTime now)
    {
        foreach (var t in Items)
            // One that cannot be written down, or has something odd, does not stop the others: it is tried again.
            try { Settle(t, now, false); if (t.Off is null) Take(t, now); }
            catch (Exception e) { _store.LogOnce($"schedule {t.Id}", e); }
        Mail(now);
        await Summarize(now);
    }

    private void Take(ScheduledTask t, DateTime now)
    {
        if ((t.Every is null ? Due(t.At, t.Days, t.Made, t.Last, now) : Turn(t, now)) is not { } slot) return;
        // Its folder may be on a disk that is not here yet, or its settings being written.
        var ready = Ready(t.Agent);
        if (t.Every is null && !ready && now - slot <= Late) return;
        var why = !ready ? Texts.T("the agent was not found, or has a problem in its settings", "o agente não foi encontrado, ou está com problema na configuração")
            : t.Every is null && now - slot > Late ? Texts.T("the computer was off", "o computador estava desligado")
            : (t.Conversation ?? Place()) is not { Length: > 0 } ? Texts.T("there is nowhere to send the answer", "não há para onde mandar a resposta") : Barred(t);
        if (why is null)
        {
            lock (_lock) Renew(t, now);
            if (Going(t) || t.Every is not null && Busy(t)) { Mark(t, slot, now, null, Texts.T("the one before did not end yet", "a anterior ainda não terminou")); return; }
            if (t.Limit > 0 && t.Used >= t.Limit) { Mark(t, slot, now, null, Texts.T("it used its tokens of today", "usou os tokens de hoje")); Tired(t, now); return; }
            // Written down first: what it runs is not a message that can be known by its id.
            if (t.Check is not null || Alone(t)) { Mark(t, slot, now, null, Texts.T("running", "rodando")); Launch(t, slot, now); return; }
            why = Give(t, Message(t, slot, now, null), now);
        }
        Mark(t, slot, now, why, Texts.T("running", "rodando"));
        if (why is null && t.Every is null) _store.Log($"schedule {t.Id}: given to {t.Agent}");
    }

    private DateTime _again;

    private async Task Summarize(DateTime now)
    {
        var at = SummaryAt();
        DateTimeOffset since;
        List<string> missed;
        DateTime slot;
        lock (_lock)
        {
            if (Time(at) is not { } time) return;
            if (_state.SummaryFor != time)
            {
                // Chosen now: the first one is the next time that this hour comes.
                var today = DateOnly.FromDateTime(now);
                (_state.SummaryFor, _state.SummaryDay) = (time, now >= today.ToDateTime(TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture)) ? today : today.AddDays(-1));
                Save();
            }
            if (now < _again || Due(time, [0, 1, 2, 3, 4, 5, 6], DateTime.MinValue, _state.SummaryDay, now) is not { } due) return;
            slot = due;
            if (now - slot > Late) { _state.SummaryDay = DateOnly.FromDateTime(slot); Save(); return; } // the next one tells about this day too
            since = _state.Told ?? DateTimeOffset.Now.AddDays(-1);
            missed = [.. _state.Missed];
        }
        var until = DateTimeOffset.Now;
        var text = Summary(_store.Trail.Since(since), missed, Open(), Spent());
        try { if (text is not null) await Send(text); }
        catch (Exception e) { _again = now.AddMinutes(5); _store.LogOnce("summary", e); return; }
        lock (_lock)
        {
            (_state.SummaryDay, _state.Told) = (DateOnly.FromDateTime(slot), until);
            _state.Missed.RemoveAll(missed.Contains);
            Save();
        }
    }

    /// <summary>Null on a day when nothing happened: nobody needs a message for that.</summary>
    internal string? Summary(List<Step> steps, List<string> missed, int open, List<(string Name, long Tokens)> spent)
    {
        // How each one ended, and not how many times it tried.
        var ends = steps.Where(s => s.What is "answered" or "accepted" or "closed" or "failed").GroupBy(s => s.Id).Select(g => g.Last()).ToList();
        var failed = ends.Where(s => s.What == "failed").ToList();
        var done = ends.Count - failed.Count;
        if (done + failed.Count + missed.Count + open == 0) return null;
        var parts = new List<string> { done == 1 ? Texts.T("1 request done", "1 pedido pronto") : Texts.T($"{done} requests done", $"{done} pedidos prontos") };
        if (failed.Count > 0) parts.Add(failed.Count == 1 ? Texts.T("1 failed", "1 falhou") : Texts.T($"{failed.Count} failed", $"{failed.Count} falharam"));
        if (open > 0) parts.Add(open == 1 ? Texts.T("1 waits for you", "1 espera você") : Texts.T($"{open} wait for you", $"{open} esperam você"));
        var text = $"📊 *{Texts.T("Summary", "Resumo")}*: {string.Join(", ", parts)}.";
        foreach (var g in failed.GroupBy(s => s.Who ?? "").Take(8)) text += $"\n⚠️ {NameOf(g.Key)}: {Texts.T($"{g.Count()} failed", $"{g.Count()} com falha")}";
        if (missed.Count > 0) text += "\n" + string.Join('\n', missed.Take(8).Select(m => $"🗓️ {Texts.T("Did not run", "Não rodou")}: {m}")) + (missed.Count > 8 ? $"\n🗓️ +{missed.Count - 8}" : "");
        if (spent.Where(s => s.Tokens > 0).OrderByDescending(s => s.Tokens).Take(5).ToList() is { Count: > 0 } most)
            text += "\n" + Texts.T("Tokens today, about: ", "Tokens de hoje, estimativa: ") + string.Join(", ", most.Select(s => $"{s.Name} {Count(s.Tokens)}"));
        return Secrets.Hide(text);
    }

    internal static string Count(long tokens) => tokens >= 1_000_000 ? (tokens / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + Texts.T(" M", " mi") : tokens >= 1000 ? $"{tokens / 1000} {Texts.T("k", "mil")}" : $"{tokens}";
}
