using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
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
    /// <summary>A message of a conversation that has no answer yet.</summary>
    public bool Owed { get; set; }
    /// <summary>The one whose id was typed, when several went together.</summary>
    public string? With { get; set; }
    /// <summary>It is in the record of the conversation of that terminal: the CLI has it.</summary>
    public bool Read { get; set; }
    /// <summary>It was already typed once in the middle of a turn: if that did not work, it waits until the terminal is free.</summary>
    public bool Mid { get; set; }
    /// <summary>How many times it was typed.</summary>
    public int Tries { get; set; }
    /// <summary>The terminal ended its turn without an answer, and was reminded of it.</summary>
    public bool Reminded { get; set; }

    /// <summary>A task: who gave it, as "agent:id" or "terminal:id", or empty for the person. Null for a message of a conversation.</summary>
    public string? By { get; set; }
    /// <summary>What the agent was working on when it gave the task, so that what comes next goes back to the same conversation.</summary>
    public QueuedMessage? For { get; set; }
    /// <summary>News of a task, for the terminal that gave it: nobody waits for an answer to this one.</summary>
    public bool Note { get; set; }
    public DateTime At { get; set; }
    /// <summary>Empty while it is not over; done, or closed when the terminal ended first.</summary>
    public string Over { get; set; } = "";
    public string? Answer { get; set; }
    /// <summary>What the terminal is stopped at.</summary>
    public string? Question { get; set; }
    /// <summary>There is something that whoever gave it does not know yet.</summary>
    public bool News { get; set; }
    /// <summary>How many times there was something new: the same question may come twice, and whoever gave it hears both.</summary>
    public int Event { get; set; }

    /// <summary>A long answer that went out only in part: which one, and how many of its parts are already there. The same one again goes on from there.</summary>
    public string? Partly { get; set; }
    public int Parts { get; set; }
    /// <summary>One of those parts, or what was sent last, is at the courier and did not go out yet.</summary>
    public bool Held { get; set; }

    /// <summary>How many answers to it are on their way out now. It is still owed, also on disk, and meanwhile nobody reminds, types again or gives up.</summary>
    internal int Leaving;
    internal bool Waits => Owed && Leaving == 0;

    internal string Batch => With ?? Id;
    /// <summary>The same for what is told again, and another for what is new, also when the count was not written down before a fall.</summary>
    internal string NewsId => $"{Id}-{Event}-{Store.KeyOf($"{View.State}\n{Question ?? Answer}")}";
    internal void HasNews() => (News, Event) = (true, Event + 1);
    internal bool Running => By is not null && !Note && Typed && Over.Length == 0;
    internal TaskView View => new() { Id = Id, Terminal = Terminal, Text = Message.Text, Answer = Answer, Question = Question, State = Over.Length > 0 ? Over : Question is not null ? "asking" : !Typed ? "queued" : "working" };
}

public sealed class DeliveryState
{
    public List<Delivery> Items { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    /// <summary>Terminals that a restart of the computer cut in the middle of a work, and were not told to go on yet.</summary>
    public List<Resumption> Cut { get; set; } = [];
    /// <summary>When the computer restarted in the middle of a work, lately.</summary>
    public List<DateTime> Restarts { get; set; } = [];
}

public sealed class Resumption
{
    public string Id { get; set; } = "";
    public string Terminal { get; set; } = "";
    public DateTime Since { get; set; }
    public DateTime At { get; set; }
    public int Tries { get; set; }
}

/// <summary>
/// Hands messages to a terminal that is open, as if the person had typed them. A closed one is opened first, hidden, in the same conversation.
/// Nothing is typed while it waits for an approval: an Enter there would accept what nobody read. While it works, it gets the messages of conversations, since
/// someone waits there; a task waits until it is free, is followed until it ends, and whoever gave it hears about it.
/// </summary>
internal sealed class Deliveries
{
    public const string Prefix = "terminal:";
    private const int Longest = 6000;

    private readonly string _file;
    private readonly Store _store;
    private readonly DeliveryState _state;
    private readonly Lock _lock = new();
    private Task _loop = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>The terminal now, or null when it is closed.</summary>
    internal required Func<string, LiveSession?> Look { get; init; }
    internal required Func<string, Task> Open { get; init; }
    internal required Action<LiveSession, string> Type { get; init; }
    /// <summary>Types in the middle of a turn, if that is safe now. With no text, sends what the CLI kept for the end of it.</summary>
    internal Func<LiveSession, string, Slipped> Slip { get; init; } = (_, _) => Slipped.NotNow;
    internal required Func<Delivery, string, bool, Task<bool>> Send { get; init; }
    /// <summary>The answer to what was typed, given its text and when. Null when it is not there.</summary>
    internal Func<LiveSession, string, DateTime, string?> Said { get; init; } = (_, _, _) => null;
    /// <summary>Whether what was typed is in the record of the terminal. Null when that cannot be known.</summary>
    internal Func<LiveSession, string, bool?> Took { get; init; } = (_, _) => null;
    /// <summary>Shows on the messages themselves that they were read, or are finished.</summary>
    internal Action<string, IEnumerable<string>> Mark { get; init; } = (_, _) => { };
    /// <summary>Tells the conversation of a message what became of it.</summary>
    internal Action<Delivery, string> Warn { get; init; } = (_, _) => { };
    internal Func<LiveSession, string> Screen { get; init; } = _ => "";
    /// <summary>Tells whoever gave a task about it.</summary>
    internal Action<Delivery> Tell { get; init; } = _ => { };
    /// <summary>How long someone waits before hearing that the message arrived. Zero: they are never told.</summary>
    internal Func<TimeSpan> ReceivedAfter { get; init; } = () => TimeSpan.Zero;
    internal TimeSpan Step { get; init; } = TimeSpan.FromSeconds(2);
    internal TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(2);

    public Deliveries(Store store)
    {
        (_store, _file) = (store, store.PathOf("deliveries.json"));
        _state = Store.Read(_file, FileJson.Default.DeliveryState);
        // The ones of a message that is no longer here, left by a fall.
        try
        {
            if (Directory.Exists(_store.PathOf(Folder)))
                foreach (var f in Directory.GetFiles(_store.PathOf(Folder)).Where(f => !_state.Items.Any(d => d.Id == Path.GetFileNameWithoutExtension(f)))) File.Delete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _store.LogOnce(Folder, e); }
    }

    // ---------------------------------------------------------------- messages that do not fit

    private const string Folder = "messages";

    /// <summary>What is typed. A message that does not fit there is in a file before this returns: when it cannot be written, nothing may be typed.</summary>
    private string Compose(List<Delivery> all, bool mid = false)
    {
        if (all is not [{ By: null, Note: false } d] || Plain(d).Length <= Longest) return Line(all, Atray, mid);
        var (extension, text) = LongMessage.Whole(d.Message.Text);
        var file = _store.PathOf(Folder, d.Id + extension);
        if (!File.Exists(file)) Store.WriteText(file, text); // it may have been written the time before: it is the same
        return Line(d, Atray, mid, file);
    }

    /// <summary>All of a message of a conversation, however long. It changes nothing.</summary>
    internal string Text(string id)
    {
        lock (_lock) return LongMessage.Whole((_state.Items.FirstOrDefault(d => d.By is null && d.Id == id) ?? throw new ArgumentException($"There is no message {id}.")).Message.Text).Text;
    }

    /// <summary>The terminal that a message of a conversation went to.</summary>
    internal string? TerminalOfMessage(string id) { lock (_lock) return _state.Items.FirstOrDefault(d => d.By is null && d.Id == id)?.Terminal; }

    private void Drop(IEnumerable<Delivery> gone)
    {
        foreach (var file in gone.Where(d => d.By is null).SelectMany(d => new[] { ".json", ".txt" }, (d, extension) => _store.PathOf(Folder, d.Id + extension)))
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next start takes it */ }
    }

    /// <summary>A question that someone at the computer answers right away is no news.</summary>
    internal TimeSpan Attention { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long a free terminal has to say what it answered.</summary>
    internal TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Whether the news of a task may open the terminal: not one that the person closed.</summary>
    internal Func<string, bool> Asleep { get; init; } = _ => false;

    /// <summary>Something is on its way to this terminal, or it owes an answer.</summary>
    internal bool Busy(string terminal)
    {
        lock (_lock) return _state.Cut.Any(c => c.Terminal == terminal) || _state.Items.Any(d => d.Terminal == terminal && (!d.Typed || d.Running || d.Owed || DateTime.UtcNow - d.At < Patience));
    }

    /// <summary>
    /// The owner stopped the terminal: nobody waits for an answer to the messages it had, nor to the ones in line, and it is not reminded of them. Whoever wrote
    /// one in another conversation than <paramref name="by"/> is told. Tasks stay: who gave them hears how they ended.
    /// </summary>
    internal int Stopped(string terminal, string by)
    {
        List<Delivery> left;
        lock (_lock)
        {
            left = [.. _state.Items.Where(d => d.Terminal == terminal && d.By is null && d.Waits)];
            foreach (var d in left) d.Owed = false;
            _state.Items.RemoveAll(d => left.Contains(d) && !d.Typed);
            _state.Cut.RemoveAll(c => c.Terminal == terminal);
            SaveOrLater();
        }
        Drop(left.Where(d => !d.Typed));
        foreach (var d in left) Track(d, "failed", "the owner stopped the terminal before it answered");
        foreach (var talk in left.Where(d => d.Message.From != by).GroupBy(d => d.Message.From)) Warn(talk.Last(), Notices.Stopped);
        return left.Count(d => !d.Typed);
    }

    internal int Waiting(string terminal) { lock (_lock) return _state.Items.Count(d => d.Terminal == terminal && !d.Typed); }

    /// <summary>On disk before this returns, or it throws and nothing of it stays here: it can be given again. False for a message that was already here.</summary>
    internal bool Add(string terminal, QueuedMessage m)
    {
        lock (_lock)
        {
            if (_state.Seen.Contains(m.Id)) { _store.Trail.Put(m, "repeated", Prefix + terminal); return false; }
            Put(new() { Terminal = terminal, Message = m, Owed = true }, m.Id);
            _store.Trail.Put(m, "queued", Prefix + terminal);
        }
        Wake();
        return true;
    }

    private Delivery Put(Delivery d, string? seen = null)
    {
        d.Id = Store.NewId();
        var (items, ids) = (_state.Items, _state.Seen);
        // The last ones stay, for an answer that comes late.
        var old = items.Where(x => x is { Typed: true, Running: false, News: false, Owed: false }).SkipLast(100).ToHashSet();
        // New lists, so that the ones from before are whole if this cannot be written: a message that is here and not on disk would pass for one that is kept.
        _state.Items = [.. items.Where(x => !old.Contains(x)), d];
        if (seen is not null) _state.Seen = [.. ids.TakeLast(199), seen];
        SaveOr(() => (_state.Items, _state.Seen) = (items, ids));
        Drop(old);
        return d;
    }

    /// <summary>Gives a task to a terminal. It is typed when the terminal is free, after what is already waiting there.</summary>
    internal string Give(string terminal, string text, string by, string name, QueuedMessage? about, string? once = null)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Length == 0) throw new ArgumentException("The task is empty.");
        if (Quoted(text).Length > Longest) throw new ArgumentException($"The task is too long to be typed: {text.Length} characters. Write it to a file in the project and send the path of the file.");
        string id;
        lock (_lock)
        {
            if (once is not null && _state.Seen.Contains(once)) return "";
            if (by.Length > 0 && _state.Items.Count(d => d.Terminal == terminal && !d.Typed) >= 20) throw new InvalidOperationException("This terminal already has 20 tasks waiting.");
            id = Put(new() { Terminal = terminal, By = by, For = about, Message = new() { Text = text, From = name, At = DateTimeOffset.Now } }, once).Id;
        }
        Wake();
        return id;
    }

    /// <summary>News for a terminal, about a task that it gave. The ones with the same <paramref name="once"/> are typed only once.</summary>
    internal void Note(string terminal, string text, string? once = null)
    {
        lock (_lock)
        {
            if (once is not null && _state.Seen.Contains(once)) return;
            Put(new() { Terminal = terminal, By = "", Note = true, Message = new() { Text = text, At = DateTimeOffset.Now } }, once);
        }
        Wake();
    }

    private readonly Dictionary<string, DateTime> _awaited = [];

    /// <summary>
    /// A task by its id, or the last one of a terminal. When who asks is who gave it, they know now, and are not told again; while they keep
    /// <paramref name="waiting"/>, they are not told either.
    /// </summary>
    internal TaskView? Task(string id, string by, bool waiting)
    {
        lock (_lock)
        {
            var d = _state.Items.FirstOrDefault(x => x is { By: not null, Note: false } && x.Id == id) ?? _state.Items.LastOrDefault(x => x is { By: not null, Note: false } && x.Terminal == id);
            if (d is null) return null;
            if (d.By == by)
            {
                if (waiting) _awaited[d.Id] = DateTime.UtcNow + Step * 5;
                if (d.News) { d.News = false; SaveOrLater(); }
            }
            return d.View;
        }
    }

    /// <summary>A task that this one gave did not end.</summary>
    internal bool Has(string by) { lock (_lock) return _state.Items.Any(d => d.By == by && d.Over.Length == 0); }

    /// <summary>Who gave the task that <see cref="Task"/> would answer with.</summary>
    internal string? GiverOf(string id) { lock (_lock) return (_state.Items.FirstOrDefault(x => x is { By: not null, Note: false } && x.Id == id) ?? _state.Items.LastOrDefault(x => x is { By: not null, Note: false } && x.Terminal == id))?.By; }

    internal string? TerminalOfTask(string id) { lock (_lock) return _state.Items.FirstOrDefault(x => x is { By: not null, Note: false } && x.Id == id)?.Terminal; }

    internal Dictionary<string, TaskView> Tasks() { lock (_lock) return _state.Items.Where(d => d is { By: not null, Note: false }).GroupBy(d => d.Terminal).ToDictionary(g => g.Key, g => (g.FirstOrDefault(d => d.Over.Length == 0) ?? g.Last()).View); }

    /// <summary>An agent gave a task because of this message, and it did not end.</summary>
    internal bool Pending(string message) { lock (_lock) return _state.Items.Any(d => d is { By.Length: > 0, Note: false } && (d.Over.Length == 0 || d.News) && (d.For?.Answers ?? d.For?.Id) == message); }

    /// <summary>The terminal left the list. Whoever waits for an answer from there hears that it does not come.</summary>
    internal void Forget(string terminal)
    {
        List<Delivery> gone;
        lock (_lock)
        {
            gone = [.. _state.Items.Where(d => d.Terminal == terminal)];
            if (_state.Cut.RemoveAll(c => c.Terminal == terminal) == 0 && gone.Count == 0) return;
            _state.Items.RemoveAll(gone.Contains);
            SaveOrLater();
        }
        Drop(gone);
        foreach (var d in gone.Where(d => d.Waits)) { Track(d, "failed", "the terminal left the list"); Warn(d, Notices.Gone); }
    }

    /// <summary>
    /// Someone asked for the terminal to be closed, and it is. What it was asked to do ends here, begun or not, or the queue would open it again; whoever gave it
    /// hears about it, unless it is who closed it. Returns how many messages of conversations it still owes: a person waits for those, and they do open it.
    /// </summary>
    internal int Closed(string terminal, string by)
    {
        List<Delivery> notes;
        int owed;
        lock (_lock)
        {
            _state.Cut.RemoveAll(c => c.Terminal == terminal);
            notes = [.. _state.Items.Where(d => d.Terminal == terminal && d is { Note: true, Typed: false })];
            _state.Items.RemoveAll(notes.Contains);
            foreach (var d in _state.Items.Where(d => d.Terminal == terminal && d is { By: not null, Note: false, Over.Length: 0 }))
            {
                (d.Over, d.Answer, d.Question) = ("closed", d.Typed ? null : "the terminal was closed before this began, and nothing of it was done.", null);
                d.Typed = true;
                if (d.By == by) d.News = false; else d.HasNews();
            }
            owed = _state.Items.Count(d => d.Terminal == terminal && d.Owed);
            SaveOrLater();
        }
        Drop(notes);
        Wake();
        return owed;
    }

    public void Wake() { lock (_lock) if (_loop.IsCompleted && (_unsaved || _state.Cut.Count > 0 || _state.Items.Any(d => !d.Typed || d.Running || d.News || d.Owed))) _loop = System.Threading.Tasks.Task.Run(Work); }

    // ---------------------------------------------------------------- after a restart of the computer

    /// <summary>
    /// These were in the middle of a work when the computer stopped: each one is told to go on as soon as it is free. Not when it is the third time in an
    /// hour: the work itself may be what brings the computer down.
    /// </summary>
    internal void Resume(List<string> terminals)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            _state.Restarts.RemoveAll(t => now - t > TimeSpan.FromHours(1) || t > now);
            _state.Restarts.Add(now);
            if (_state.Restarts.Count > 2) { _state.Cut.Clear(); _store.Log($"the computer restarted {_state.Restarts.Count} times in an hour: nobody is told to go on ({string.Join(", ", terminals)})"); }
            else foreach (var t in terminals.Where(t => !_state.Cut.Any(c => c.Terminal == t))) _state.Cut.Add(new() { Id = Store.NewId(), Terminal = t, Since = now });
            SaveOrLater();
        }
        Wake();
    }

    internal void Leave(string terminal) { lock (_lock) if (_state.Cut.RemoveAll(c => c.Terminal == terminal) > 0) SaveOrLater(); }

    /// <summary>Of these, the ones that were not told to go on yet.</summary>
    internal List<string> StillCut(IEnumerable<string> terminals) { lock (_lock) return [.. terminals.Where(t => _state.Cut.Any(c => c.Terminal == t))]; }

    private static string Mention(Resumption c) => Texts.T($"(restart {c.Id})", $"(reinício {c.Id})");
    internal static string Line(Resumption c) => Texts.T(
        $"[Agent Tray] The computer restarted while you had work going on {Mention(c)}. Go on from where you stopped. First see what is already done, so as not to do it twice, and what ran in the background: commands, monitors and helpers were cut, so start again the ones still needed, and check your schedules. If you were waiting for an approval or an answer, ask again. If there is nothing left to do, just say so. [end]",
        $"[Agent Tray] O computador reiniciou enquanto você tinha trabalho em andamento {Mention(c)}. Continue de onde parou. Antes, veja o que já ficou pronto, para não fazer duas vezes, e o que rodava em segundo plano: comandos, monitores e ajudantes foram interrompidos, então ligue de novo os que ainda servem e confira os seus agendamentos. Se esperava uma aprovação ou uma resposta, peça de novo. Se não falta nada, só diga isso. [end]");

    private async Task GoOn(Resumption c)
    {
        void Over(string how) { lock (_lock) { _state.Cut.Remove(c); SaveOrLater(); } _store.Log($"terminal {c.Terminal}, after the restart: {how}"); }
        var live = Look(c.Terminal);
        if (c.Tries > 0 && live is not null && Took(live, Mention(c)) is not false) { Over("told to go on"); return; }
        // One that is there may be long at work, or stopped until the person signs in. The message is worth it later too: what ran in the background is still off.
        if (DateTime.UtcNow - c.Since > Patience * (live is null ? 30 : 360)) { Over("could not be told to go on"); return; }
        if (live is null && Been(c.Terminal) > Patience && (!_opened.TryGetValue(c.Terminal, out var t) || DateTime.UtcNow - t > Patience)) { _opened[c.Terminal] = DateTime.UtcNow; await Open(c.Terminal); }
        if (live is not null) _since.Remove(c.Terminal);
        if (live is not { Ready: true, Status: "idle" } || DateTime.UtcNow - c.At < Silence) return;
        if (c.Tries >= 3) { Over("typed three times, and it did not take it"); return; }
        lock (_lock)
        {
            var before = (c.Tries, c.At);
            (c.Tries, c.At) = (c.Tries + 1, DateTime.UtcNow);
            SaveOr(() => (c.Tries, c.At) = before);
        }
        Type(live, Line(c));
        await System.Threading.Tasks.Task.Delay(Step * 2);
    }

    private static string Tag(Delivery d) => $"Task {d.Id}";
    /// <summary>What is looked for in the record of the CLI, to know which answer is to this one.</summary>
    internal static string Trace(Delivery d) => d.By is "" ? OneLine(d.Message.Text) is var t && t.Length > 60 ? t[..60] : t : Tag(d) + " from";
    private static string OneLine(string text) => text.Contains('\n') ? Quoted(text) : new(text.Where(c => !char.IsControl(c)).ToArray());
    internal static string Quoted(string text) => "\"" + new string(JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString().Where(c => !char.IsControl(c)).ToArray()) + "\"";

    /// <summary>
    /// One line, whatever the message has: JSON escapes the rest. The end is not free text, so no completion list is open at the Enter. With
    /// <paramref name="file"/>, where all of a message that does not fit is, the whole line fits. It says so outside of the message, where nobody else writes.
    /// </summary>
    internal static string Line(Delivery d, string atray, bool mid = false, string? file = null)
    {
        if (d.Note) return $"[Agent Tray] {OneLine(d.Message.Text)} [end]";
        if (d.By is "") return OneLine(d.Message.Text) + (d.Message.Text.Contains('@') ? " " : ""); // the space closes the list of files
        if (d.By?.StartsWith(Agenda.Giver) == true) return $"[Agent Tray] {Tag(d)} from the schedule of this computer: {Quoted(d.Message.Text)} (Finish it all before you end your turn: your last message goes out by itself.) [end]";
        if (d.By is not null) return $"[Agent Tray] {Tag(d)} from {d.Message.From}, who works for the owner of this computer: {Quoted(d.Message.Text)} (Finish it all before you end your turn: your last message goes back to them by itself.) [end]";
        var where = d.Message.From[(d.Message.From.IndexOf('/') + 1)..];
        var more = file is null ? "" : $"This one is long, and here is only the start of it: a text that ends in … goes on. Before you do anything about it, read all of it with: {atray} message {d.Id} (the same is in the file \"{file.Replace('\\', '/')}\"). There, a long text is a list of pieces to be joined. If you cannot read all of it, do not act on the start: answer that they should send it again in parts. ";
        var text = Plain(d);
        if (file is not null) text = LongMessage.Brief(text, Math.Max(Longest - Around("").Length, 1000));
        else if (text.Length > Longest) text = Agent.Short(text, Longest);
        return Around(text);
        string Around(string message) => $"[Agent Tray] The owner of this computer connected the conversation \"{where}\" to this terminal and wants you to answer what arrives there. Do what its `authority` allows and send your answer with: {atray} reply {d.Id} \"your answer\" (or - to read a long one from standard input). What you write here does not reach them. {(mid ? Midway : "")}{more}The message: {message} [end]";
    }

    private const string Midway = "You are in the middle of something, and someone waits: answer now, even if only to say where things are, and then go on with what you were doing, unless the message changes it. ";

    private static string Plain(Delivery d) => new(d.Message.Text.Where(c => !char.IsControl(c)).ToArray());

    /// <summary>What waited together goes together, in one turn. Each message keeps its own id and authority.</summary>
    internal static string Line(List<Delivery> all, string atray, bool mid = false)
    {
        if (all.Count == 1) return Line(all[0], atray, mid);
        var last = all[^1];
        var where = last.Message.From[(last.Message.From.IndexOf('/') + 1)..];
        return $"[Agent Tray] The owner of this computer connected the conversation \"{where}\" to this terminal and wants you to answer what arrives there. {all.Count} messages waited while you worked. Read them all before you start: a later one may change an earlier one. For each one do only what its own `authority` allows. Send one answer to all with: {atray} reply {last.Id} \"your answer\" (or - to read a long one from standard input), or answer one alone with its own id. What you write here does not reach them. {(mid ? Midway : "")}The messages, oldest first: {string.Join(" ", all.Select(d => $"({d.Id}) {Plain(d)}"))} [end]";
    }

    /// <summary>The next one and, when it is of a conversation, what comes right after it from the same place, while it fits.</summary>
    private List<Delivery> Together(Delivery d)
    {
        if (d.By is not null) return [d];
        var size = 0;
        lock (_lock)
            return [.. _state.Items.Where(x => x.Terminal == d.Terminal && !x.Typed).SkipWhile(x => x != d).TakeWhile(x => x.By is null && x.Message.From == d.Message.From && ((size += Plain(x).Length + 10) <= Longest || x == d))];
    }

    /// <summary>
    /// Answers a message, in the account and the conversation it came from. When only some parts of a long one went out, the same one again sends the
    /// others; another text starts over. Null when it went out, or what whoever answers has to know.
    /// </summary>
    public async Task<string?> Reply(string id, string text)
    {
        // A CLI may give up on a command that takes long, and run it again while the first one is still sending: that is the same answer, and not a second one.
        var mine = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string?>? same = null;
        lock (_lock)
        {
            if (_replies.TryGetValue(id, out var now) && now.Text == text) same = now.End;
            else _replies[id] = (text, mine.Task);
        }
        if (same is not null) return await same;
        try
        {
            var said = await Answer(id, text);
            mine.SetResult(said);
            return said;
        }
        catch (Exception e)
        {
            mine.SetException(e);
            _ = mine.Task.Exception; // seen, also when nobody else waits for it
            throw;
        }
        finally { lock (_lock) if (_replies.TryGetValue(id, out var last) && last.End == mine.Task) _replies.Remove(id); }
    }

    /// <summary>The answers on their way out, by the id that was typed.</summary>
    private readonly Dictionary<string, (string Text, Task<string?> End)> _replies = [];

    private async Task<string?> Answer(string id, string text)
    {
        Delivery d;
        lock (_lock) d = _state.Items.FirstOrDefault(x => x.By is null && x.Id == id) ?? throw new ArgumentException($"There is no message {id}.");
        if (text.Trim().Length == 0) throw new ArgumentException("The answer is empty.");
        List<Delivery> all, owed;
        bool held;
        List<string> parts = text.Trim() == "[silent]" ? [] : Courier.Split(text);
        // Of the parts, and not of the text: a version that cuts in another way does not go on from there.
        var which = parts.Count > 1 ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts)))) : null;
        int gone;
        lock (_lock)
        {
            if (d.Partly != which) (d.Partly, d.Parts, d.Held) = (which, 0, false);
            (gone, held) = (d.Parts, d.Held);
            // The id that was typed is of all that went together; another one, only of its own message.
            all = d.Id == d.Batch ? [.. _state.Items.Where(x => x.By is null && x.Batch == d.Id)] : [d];
            // Before it goes out, so that "I got it" does not come after the answer. Owed until it is out: a fall on the way does not forget it.
            foreach (var x in all) { x.Leaving++; x.Typed = true; }
            SaveOrLater(); // the answer is worth more than the record: it goes even when this cannot be written
        }
        try
        {
            if (parts.Count > 0 && !(d.Message.Voice && text.Length <= 1000 && await Out(text, true)))
                for (var i = gone; i < parts.Count; i++)
                {
                    if (!await Out(parts[i], false)) throw new InvalidOperationException("The courier refused the message. It was not sent.");
                    // The last one is written with the end, below. Another answer to the same message may have begun meanwhile: then this count is not of this one.
                    if (i < parts.Count - 1) lock (_lock) if (d.Partly == which) { (d.Parts, d.Held) = (i + 1, held); SaveOrLater(); }
                }
        }
        catch
        {
            lock (_lock) foreach (var x in all) x.Leaving--;
            Wake();
            throw;
        }
        lock (_lock)
        {
            owed = [.. all.Where(x => x.Owed)];
            foreach (var x in all) { x.Leaving--; x.Owed = false; }
            if (d.Partly == which) (d.Partly, d.Parts, d.Held) = (null, 0, false);
            SaveOrLater();
        }
        foreach (var x in owed) Track(x, parts.Count == 0 ? "closed" : held ? "accepted" : "answered", parts.Count == 0 ? "it chose not to answer" : held ? Courier.Kept : null);
        Mark(Marks.Done, all.Select(x => x.Message.Id));
        return held ? "ok, but it may not be there yet: the courier has it, and sends it when it can. Do not send it again." : null;

        async Task<bool> Out(string part, bool voice)
        {
            var one = Apart(d);
            if (!await Send(one, part, voice)) return false;
            held |= one.Held;
            return true;
        }
    }

    /// <summary>For one sending: a notice and an answer may leave together, and each one is held or not by itself.</summary>
    private static Delivery Apart(Delivery d) => new() { Id = d.Id, Terminal = d.Terminal, Message = d.Message };

    private void Track(Delivery d, string what, string? why = null) { if (d.By is null) _store.Trail.Put(d.Message, what, Prefix + d.Terminal, why); }

    private readonly Dictionary<string, DateTime> _since = [], _opened = [];
    private readonly Dictionary<string, int> _calm = [];

    private async Task Work()
    {
        _since.Clear();
        _calm.Clear();
        while (true)
        {
            var wait = Step * 1.5;
            try { if (await Round() is { } soon) wait = soon; else return; }
            // Every message goes through here: whatever happens, this does not end while there is one.
            catch (Exception e) { _store.LogOnce("messages for terminals", e); }
            await System.Threading.Tasks.Task.Delay(wait);
        }
    }

    /// <summary>News that nobody heard, by their id: when they are told again, and how many times it was tried.</summary>
    private readonly Dictionary<string, (DateTime At, int Tries)> _later = [];

    /// <summary>One look at all that waits. How long until the next one, or null when nothing is left.</summary>
    private async Task<TimeSpan?> Round()
    {
        List<Delivery> next, news;
        List<Resumption> cut;
        lock (_lock) { if (_unsaved) SaveOrLater(); cut = [.. _state.Cut]; }
        foreach (var c in cut) await Typing(c.Terminal, () => GoOn(c));
        lock (_lock)
        {
            // Until a task ends, nothing else is typed there: its answer would be mixed with another.
            // What was cut by a restart goes on first: until then, what it left halfway would pass for its answer.
            next = [.. _state.Items.Where(d => (!d.Typed || d.Running) && !_state.Cut.Any(c => c.Terminal == d.Terminal)).GroupBy(d => d.Terminal).Select(g => g.FirstOrDefault(d => d.Running) ?? g.First())];
            news = [.. _state.Items.Where(d => d.News && (!_awaited.TryGetValue(d.Id, out var t) || t < DateTime.UtcNow) && (!_later.TryGetValue(d.NewsId, out var l) || l.At <= DateTime.UtcNow))];
            if (next.Count == 0 && _state.Cut.Count == 0 && !_unsaved && !_state.Items.Any(d => d.News || d.Owed)) { _awaited.Clear(); _later.Clear(); _loop = System.Threading.Tasks.Task.CompletedTask; return null; }
            foreach (var d in news) d.News = false;
            if (news.Count > 0) SaveOrLater();
        }
        foreach (var d in news)
        {
            var id = d.NewsId;
            if (await Safely(d.Terminal, () => { Tell(d); return System.Threading.Tasks.Task.CompletedTask; })) { _later.Remove(id); continue; }
            // Nobody heard it. Each time it waits longer.
            var tries = _later.GetValueOrDefault(id).Tries;
            _later[id] = (DateTime.UtcNow + TimeSpan.FromTicks(Math.Min(Step.Ticks << Math.Min(tries, 10), TimeSpan.FromMinutes(10).Ticks)), tries + 1);
            lock (_lock) { d.News = true; SaveOrLater(); }
        }
        await Receive();
        foreach (var d in next) await Typing(d.Terminal, () => d.Running ? Follow(d) : d.Typed || !Here(d) ? System.Threading.Tasks.Task.CompletedTask : Hand(d)); // answered a moment ago: nothing to type
        return next.Any(d => !d.Typed) || news.Count > 0 ? Step : Step * 1.5;
    }

    private readonly Dictionary<string, int> _rest = [];
    private readonly Dictionary<string, DateTime> _free = [], _gone = [];

    /// <summary>
    /// Follows each message until it has an answer, and tells the conversation that it arrived: soon when the terminal is busy and cannot take it, or later when there is
    /// no answer. Once for all that is waiting from there.
    /// </summary>
    private async Task Receive()
    {
        List<Delivery> owed;
        lock (_lock) owed = [.. _state.Items.Where(d => d.Waits && !_state.Cut.Any(c => c.Terminal == d.Terminal))];
        foreach (var terminal in owed.GroupBy(d => d.Terminal)) await Typing(terminal.Key, () => Receive(terminal.Key, [.. terminal]));
    }

    private async Task Receive(string terminal, List<Delivery> owed)
    {
        var live = Look(terminal);
        await Settle(terminal, live, [.. owed.Where(d => d.Typed).GroupBy(d => d.Batch).Select(g => g.ToList())]);
        if (ReceivedAfter() is var after && after <= TimeSpan.Zero) return;
        foreach (var talk in owed.Where(d => d.Waits).GroupBy(d => d.Message.From))
        {
            if (talk.All(d => d.Message.Received)) continue;
            var told = talk.Any(d => d.Message.Received);
            // One at work gets it in a moment, and answers by itself.
            var busy = live is { Status: "working" or "waiting" } && talk.Any(d => !d.Typed && DateTimeOffset.Now - d.Message.At > Step * 10);
            if (!told && !busy && !talk.Any(d => DateTimeOffset.Now - d.Message.At > after)) continue;
            lock (_lock) { foreach (var d in talk) d.Message.Received = true; SaveOrLater(); }
            if (!told) Say(talk.Last(), busy ? Received.Busy : Received.Slow, () => talk.Any(d => d.Waits));
        }
    }

    /// <summary>
    /// Whether what was typed was read, and what to do when the terminal is free and there is no answer: type again what it never took, remind it once of
    /// what it did, and in the end tell the conversation. A message is never left without one of these.
    /// </summary>
    private async Task Settle(string terminal, LiveSession? live, List<List<Delivery>> typed)
    {
        if (live is not null)
            foreach (var one in typed.Where(b => !b[0].Read && Took(live, Trace(b[0].Batch)) == true))
            {
                lock (_lock) { foreach (var d in one) d.Read = true; SaveOrLater(); }
                foreach (var d in one) Track(d, "read");
                Mark(Marks.Read, one.Select(d => d.Message.Id));
            }
        if (live is { Cli: "grok", Status: "working" } && MidTurn.CanPush(live.Seen ?? "") && typed.Any(b => b[0] is { Mid: true, Read: false })) Slip(live, "");
        static TimeSpan Since(Dictionary<string, DateTime> from, string key) { if (!from.TryGetValue(key, out var t)) from[key] = t = DateTime.UtcNow; return DateTime.UtcNow - t; }
        if (typed.Count == 0) { _rest.Remove(terminal); _free.Remove(terminal); _gone.Remove(terminal); return; }
        if (live is null)
        {
            _rest.Remove(terminal);
            _free.Remove(terminal);
            // It may be only that Agent Tray, or the computer, is starting again.
            if (Since(_gone, terminal) is var gone && gone <= Patience) return;
            if (gone > Patience * 6) { foreach (var one in typed) GiveUp(one, one[0].Read ? Notices.NoAnswer : Notices.NotDelivered, "the terminal closed and did not open again"); return; }
            if (!_opened.TryGetValue(terminal, out var t) || DateTime.UtcNow - t > Patience) { _opened[terminal] = DateTime.UtcNow; await Open(terminal); }
            return;
        }
        _gone.Remove(terminal);
        if (live is not { Ready: true, Status: "idle" }) { _rest.Remove(terminal); _free.Remove(terminal); return; }
        // Seen free more than once: right after the typing it still is, and something in the background may give it work again.
        _rest[terminal] = _rest.GetValueOrDefault(terminal) + 1;
        if (Since(_free, terminal) <= Silence || _rest[terminal] < 3) return;
        lock (_lock) if (_state.Items.Any(d => d.Terminal == terminal && (!d.Typed || d.Running))) return; // that goes first
        var late = typed[0];
        if (!late[0].Read && Took(live, Trace(late[0].Batch)) is not null)
        {
            if (late[0].Tries >= 2) { GiveUp(late, Notices.NotDelivered, "typed twice, and the terminal did not take it"); return; }
            lock (_lock)
            {
                if (!late.All(d => d.Waits)) return; // its answer began to leave meanwhile
                foreach (var d in late) (d.Typed, d.With) = (false, null);
                SaveOrLater();
            }
            foreach (var d in late) Track(d, "retried", "the terminal did not take what was typed");
            return;
        }
        if (late[0].Reminded) { GiveUp(late, Notices.NoAnswer, "read, and no answer even after a reminder"); return; }
        lock (_lock)
        {
            if (!late.All(d => d.Waits)) return;
            foreach (var d in late) d.Reminded = true;
            SaveOrLater();
        }
        foreach (var d in late) Track(d, "reminded", "the terminal is free, and there is no answer");
        _rest.Remove(terminal);
        _free.Remove(terminal);
        Type(live, Reminder(late, Atray));
        await System.Threading.Tasks.Task.Delay(Step * 2);
    }

    private void GiveUp(List<Delivery> all, string notice, string why)
    {
        lock (_lock)
        {
            if (!all.All(d => d.Waits)) return;
            foreach (var d in all) d.Owed = false;
            SaveOrLater();
        }
        foreach (var d in all) Track(d, "failed", why);
        Warn(all[^1], notice);
    }

    private static string Trace(string id) => $" reply {id} ";

    internal static string Reminder(List<Delivery> all, string atray) =>
        $"[Agent Tray] You ended your turn, and the conversation \"{all[0].Message.From[(all[0].Message.From.IndexOf('/') + 1)..]}\" still has no answer to what you got as {string.Join(", ", all.Select(d => $"({d.Id})"))}. "
        + $"Send it now with: {atray} reply {all[0].Batch} \"your answer\" (or - to read it from standard input). Still working on it? Tell them that, and what is missing. "
        + $"Only if you already answered in another way, or nobody expects an answer, close it with: {atray} reply {all[0].Batch} \"[silent]\" [end]";

    /// <summary>How many of these leave at once.</summary>
    internal const int Senders = 3;
    private readonly SemaphoreSlim _senders = new(Senders);

    /// <summary>
    /// Tells the conversation something about a message, apart from the round: the courier may take a minute, and the other terminals do not wait for that.
    /// Whoever calls has already written down that it was told, so the next round does not say it again. Not when it is no longer <paramref name="worth"/> it.
    /// </summary>
    private void Say(Delivery d, string text, Func<bool> worth) => _ = System.Threading.Tasks.Task.Run(() => Safely(d.Terminal, async () =>
    {
        await _senders.WaitAsync();
        try
        {
            // It may have been answered while this waited for its turn.
            lock (_lock) if (!worth()) return;
            await Send(Apart(d), text, false);
        }
        finally { _senders.Release(); }
    }));

    /// <summary>It may have been taken out since the round began.</summary>
    private bool Here(Delivery d) { lock (_lock) return _state.Items.Contains(d); }

    private readonly SemaphoreSlim _typing = new(1);
    private readonly HashSet<string> _halted = [];

    /// <summary>The same, for what may type there: not in one that is being stopped.</summary>
    private async Task Typing(string terminal, Func<Task> what)
    {
        await _typing.WaitAsync();
        try { lock (_lock) if (_halted.Contains(terminal)) return; await Safely(terminal, what); }
        finally { _typing.Release(); }
    }

    /// <summary>From here on nothing is typed in this terminal, until <see cref="Resume"/>. What was being typed ends first.</summary>
    internal async Task Halt(string terminal)
    {
        lock (_lock) _halted.Add(terminal);
        if (await _typing.WaitAsync(TimeSpan.FromSeconds(10))) _typing.Release();
    }

    internal void Resume(string terminal) { lock (_lock) _halted.Remove(terminal); Wake(); }

    /// <summary>What goes wrong in one terminal does not stop the others. False when something did.</summary>
    private async Task<bool> Safely(string terminal, Func<Task> what)
    {
        try { await what(); return true; }
        catch (Exception e) { _store.LogOnce($"terminal {terminal}", e); return false; }
    }

    /// <summary>For how long it is like this.</summary>
    private TimeSpan Been(string terminal) { if (!_since.TryGetValue(terminal, out var t)) _since[terminal] = t = DateTime.UtcNow; return DateTime.UtcNow - t; }

    private async Task Hand(Delivery d)
    {
        var live = Look(d.Terminal);
        if (live is { Ready: true, Status: "idle" })
        {
            // Claude Code writes that it is free; the others are seen twice, in case the screen was changing.
            if (live.Cli != "claude" && (_calm[d.Terminal] = _calm.GetValueOrDefault(d.Terminal) + 1) < 2) return;
            // Written down first. If it stops here, a message of a conversation is missing from the record of the terminal, and is typed again.
            var all = Together(d);
            var line = Compose(all);
            lock (_lock)
            {
                var before = all.Select(x => (Of: x, x.Typed, x.At, x.Question, x.With, x.Tries)).ToList();
                foreach (var x in all) (x.Typed, x.At, x.Question, x.With, x.Tries) = (true, DateTime.UtcNow, null, all[^1].Id, x.Tries + 1);
                // Not written, not typed: a task that nobody typed must not pass for one that ended.
                SaveOr(() => { foreach (var b in before) (b.Of.Typed, b.Of.At, b.Of.Question, b.Of.With, b.Of.Tries) = (b.Typed, b.At, b.Question, b.With, b.Tries); });
            }
            _since.Remove(d.Terminal);
            _calm.Remove(d.Terminal);
            _rest.Remove(d.Terminal);
            _free.Remove(d.Terminal);
            try { Type(live, line); foreach (var x in all) Track(x, "delivered"); }
            catch (Exception e) when (d.By is not null && !d.Note) { End(d, "closed", $"It could not be typed: {e.Message}"); throw; }
            await System.Threading.Tasks.Task.Delay(Step * 2); // until the terminal says that it is working
            return;
        }
        _calm.Remove(d.Terminal);
        if (live is null)
        {
            // The news of a task do not bring back a terminal that the person closed.
            if (d.Note && !Asleep(d.Terminal)) { lock (_lock) { _state.Items.Remove(d); SaveOrLater(); } return; }
            if (d.Typed) return; // it was closed a moment ago, and this ended with it
            if (!_opened.TryGetValue(d.Terminal, out var t) || DateTime.UtcNow - t > Patience) { _opened[d.Terminal] = DateTime.UtcNow; await Open(d.Terminal); }
        }
        if (live is { Status: "working" }) { _since.Remove(d.Terminal); Interrupt(live, d.Terminal); return; }
        if (Been(d.Terminal) <= (d.By is not null && live is { Status: "waiting" } ? Attention : Patience) || d.Told) return;
        lock (_lock) { d.Told = d.Message.Received = true; SaveOrLater(); }
        if (d.By is null && live is null) Warn(d, Texts.T("⏸️ The terminal that answers here did not open. Your message is kept, and goes to it as soon as it opens.", "⏸️ O terminal que atende aqui não abriu. A sua mensagem está guardada e vai para ele assim que abrir."));
        else if (d.By is null) Say(d, Texts.T("⏸️ The terminal is stopped at a question that needs the owner. Your message is kept.", "⏸️ O terminal está parado numa pergunta que depende do dono. A sua mensagem está guardada."), () => !d.Typed);
        else if (!d.Note) lock (_lock) { d.Question = live is null ? "The terminal did not open." : Shown(live); d.HasNews(); SaveOrLater(); }
    }

    /// <summary>Whoever writes in a conversation is heard while the terminal works, even before a task that waits, or in the middle of one.</summary>
    private void Interrupt(LiveSession live, string terminal)
    {
        Delivery? d;
        lock (_lock) d = _state.Items.FirstOrDefault(x => x is { By: null, Typed: false } && x.Terminal == terminal);
        if (d is null || d.Mid || !live.Ready) return;
        var all = Together(d);
        var line = Compose(all, true);
        // Written down first, as when it is free.
        lock (_lock)
        {
            var before = all.Select(x => (Of: x, x.Typed, x.Mid, x.At, x.With)).ToList();
            foreach (var x in all) (x.Typed, x.Mid, x.At, x.With) = (true, true, DateTime.UtcNow, all[^1].Id);
            SaveOr(() => { foreach (var b in before) (b.Of.Typed, b.Of.Mid, b.Of.At, b.Of.With) = (b.Typed, b.Mid, b.At, b.With); });
        }
        var how = Slipped.Left;
        try { how = Slip(live, line); }
        finally
        {
            if (how == Slipped.Sent) foreach (var x in all) Track(x, "delivered", "in the middle of a turn");
            // An answer may have come already.
            else lock (_lock) { foreach (var x in all.Where(x => x.Waits)) (x.Typed, x.Mid, x.With) = (false, how == Slipped.Left, null); SaveOrLater(); }
        }
        if (how == Slipped.Left) _store.Log($"terminal {terminal}: typed in the middle of a turn, and not seen in its box. It goes again when it is free");
    }

    /// <summary>A task that was typed: over when the terminal is free again and its answer is there.</summary>
    private Task Follow(Delivery d)
    {
        var live = Look(d.Terminal);
        if (live is { Ready: true, Status: "idle" })
        {
            _calm[d.Terminal] = _calm.GetValueOrDefault(d.Terminal) + 1;
            if (_calm[d.Terminal] == 1) _since.Remove(d.Terminal);
            var quiet = Been(d.Terminal);
            if (_calm[d.Terminal] < 2) return System.Threading.Tasks.Task.CompletedTask;
            if ((Said(live, Trace(d), d.At) ?? OnScreen(d, live)) is { } answer) End(d, "done", answer);
            else if (quiet > Silence) End(d, "done", Screen(live).Trim() is { Length: > 0 } s ? "(What it answered could not be read. This is its screen.)\n" + s : "(What it answered could not be read.)");
            return System.Threading.Tasks.Task.CompletedTask;
        }
        if (_calm.Remove(d.Terminal)) _since.Remove(d.Terminal);
        if (live is { Status: "working" })
        {
            _since.Remove(d.Terminal);
            if (d.Question is not null) lock (_lock) { (d.Question, d.News) = (null, false); SaveOrLater(); }
            Interrupt(live, d.Terminal);
        }
        // It may be only that Agent Tray, or the computer, is starting again.
        else if (live is null) { if (Been(d.Terminal) > Patience) End(d, "closed", null); }
        else if (d.Question is null && Been(d.Terminal) > (live.Status == "waiting" ? Attention : Patience)) lock (_lock) { d.Question = Shown(live); d.HasNews(); SaveOrLater(); }
        return System.Threading.Tasks.Task.CompletedTask;
    }

    /// <summary>Antigravity keeps no record that can be read: what comes after the task on its screen is the answer, if both fit there.</summary>
    private string? OnScreen(Delivery d, LiveSession l)
    {
        if (l.Cli != "agy" || d.By is "") return null;
        var lines = Screen(l).Split('\n').Select(x => x.TrimEnd()).ToList();
        var (from, to) = (lines.FindLastIndex(x => x.EndsWith("[end]")), lines.FindLastIndex(x => x.StartsWith('>')) - 1);
        return from >= 0 && to > from + 1 && string.Join('\n', lines[(from + 1)..to]).Trim() is { Length: > 0 } text ? text : null;
    }

    private void End(Delivery d, string how, string? answer)
    {
        lock (_lock)
        {
            if (d.Over.Length > 0) return; // it was closed meanwhile
            (d.Over, d.Answer, d.Question) = (how, answer, null);
            d.HasNews();
            SaveOrLater();
        }
        _since.Remove(d.Terminal);
        _calm.Remove(d.Terminal);
    }

    /// <summary>What it is stopped at, without what looks like a password: it may end in a conversation.</summary>
    private string Shown(LiveSession l)
    {
        var screen = Screen(l);
        var text = ScreenQuestion.Read(screen)?.Text ?? string.Join('\n', screen.Split('\n').Select(x => x.TrimEnd()).Where(x => x.Length > 0).TakeLast(20));
        return text.Length > 0 ? Secrets.Hide(text) : "Its screen could not be read.";
    }

    /// <summary>How to call it from there: by its name if it is in PATH.</summary>
    private static string Atray => Programs.Find("atray") is not null ? "atray" : $"\"{Path.Combine(AppContext.BaseDirectory, "atray" + (OperatingSystem.IsWindows() ? ".exe" : "")).Replace('\\', '/')}\"";

    /// <summary>What is here is ahead of what is on disk. The loop does not end like this.</summary>
    private bool _unsaved;

    private void Save()
    {
        _unsaved = true;
        Store.Write(_file, _state, FileJson.Default.DeliveryState);
        _unsaved = false;
    }

    /// <summary>For what may only happen once it is on disk. When it cannot be written, it is as if nothing had changed, and the error goes up. Under the lock.</summary>
    private void SaveOr(Action undo)
    {
        var before = _unsaved;
        try { Save(); }
        catch { undo(); _unsaved = before; throw; }
    }

    /// <summary>For what already happened: the disk does not change that, so it is written as soon as it can be. Under the lock.</summary>
    private void SaveOrLater()
    {
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _store.LogOnce("deliveries.json", e); Wake(); }
    }
}
