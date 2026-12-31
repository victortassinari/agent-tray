using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Something that an agent does by itself at a time of the day, because the owner asked for it.</summary>
public sealed class ScheduledTask
{
    public string Id { get; set; } = "";
    public string Agent { get; set; } = "";
    /// <summary>As 08:00, in the time of the computer.</summary>
    public string At { get; set; } = "";
    /// <summary>0 is Sunday.</summary>
    public List<int> Days { get; set; } = [];
    public string Text { get; set; } = "";
    /// <summary>Where the answer goes. Null: the conversation of the approvals.</summary>
    public string? Conversation { get; set; }
    public DateTime Made { get; set; }
    /// <summary>The last day that was taken care of: done, or left out.</summary>
    public DateOnly? Last { get; set; }
}

public sealed class AgendaState
{
    public List<ScheduledTask> Items { get; set; } = [];
    /// <summary>What did not run at its time, and why, until the next summary says it.</summary>
    public List<string> Missed { get; set; } = [];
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

    internal static string When(ScheduledTask t) => (t.Days.Count == 7 ? Texts.T("every day", "todo dia") : t.Days.SequenceEqual([1, 2, 3, 4, 5]) ? Texts.T("on weekdays", "em dias úteis")
        : string.Join(", ", t.Days.Select(d => Texts.T(Names[d][0], Names[d][2])))) + Texts.T(" at ", " às ") + t.At;

    internal ScheduledTask Add(string agent, string at, string days, string text, string? conversation, DateTime now)
    {
        var t = new ScheduledTask
        {
            Id = Store.NewId(), Agent = agent, At = Time(at) ?? throw new ArgumentException($"This is not a time, as 08:00: {at}"), Text = text.Trim(), Made = now,
            Days = DaysOf(days) ?? throw new ArgumentException($"Use daily, weekdays or days as mon,wed,fri: {days}"), Conversation = string.IsNullOrWhiteSpace(conversation) ? null : conversation.Trim(),
        };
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
            try { Save(); } catch { _state.Items.Insert(i, t); throw; }
            return t;
        }
    }

    internal string Listed()
    {
        var all = Items;
        return all.Count == 0 ? Texts.T("Nothing is scheduled.", "Nada está agendado.")
            : string.Join('\n', all.OrderBy(t => t.At).Select(t => $"🗓️ {t.Id}: {NameOf(t.Agent)}, {When(t)}{(t.Conversation is { } c ? $" → {c}" : "")}\n   {Agent.Short(t.Text.ReplaceLineEndings(" "), 160)}"));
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
            if (Due(t.At, t.Days, t.Made, t.Last, now) is { } slot)
            {
                // Its folder may be on a disk that is not here yet, or its settings being written.
                var ready = Ready(t.Agent);
                if (!ready && now - slot <= Late) continue;
                var why = !ready ? Texts.T("the agent was not found, or has a problem in its settings", "o agente não foi encontrado, ou está com problema na configuração")
                    : now - slot > Late ? Texts.T("the computer was off", "o computador estava desligado")
                    : (t.Conversation ?? Place()) is not { Length: > 0 } to ? Texts.T("there is nowhere to send the answer", "não há para onde mandar a resposta")
                    // The same id for the same day: if this falls before it is written down here, the agent knows that it has it.
                    : Ask(t.Agent, new() { Id = $"schedule-{t.Id}-{slot:yyyyMMdd}", From = From + t.Id, To = to, Reply = true, By = Texts.T("the schedule of the owner", "a agenda do dono"), At = DateTimeOffset.Now, Text = Said(t, slot, now) });
                lock (_lock)
                {
                    t.Last = DateOnly.FromDateTime(slot);
                    if (why is not null) _state.Missed = [.. _state.Missed.TakeLast(19), $"{NameOf(t.Agent)}, {slot:dd/MM HH:mm}: {why}"];
                    Save();
                }
                _store.Log($"schedule {t.Id}: {(why is null ? "given to " + t.Agent : "left out, " + why)}");
            }
        await Summarize(now);
    }

    private static string Said(ScheduledTask t, DateTime slot, DateTime now) =>
        $"[Agent Tray: this is a task that the owner scheduled, {When(t)}.{(now - slot > TimeSpan.FromMinutes(10) ? $" It is late: it was for {slot:HH:mm}." : "")} Nobody waits in front of it. Your answer goes to the owner as a message: say only what matters. If there is nothing worth saying, answer [silent].]\n{t.Text}";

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
