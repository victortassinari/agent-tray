using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Something that a conversation has to know: a message of it reached nobody, or has no answer.</summary>
public sealed class Notice
{
    /// <summary>The message it is about, which it quotes.</summary>
    public string Id { get; set; } = "";
    /// <summary>Route, as account/conversation.</summary>
    public string From { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Only if nobody took the message until then: another program may be listening to that conversation.</summary>
    public bool UnlessRead { get; set; }
    /// <summary>Then, why nobody had it.</summary>
    public string? Why { get; set; }
    public DateTime Due { get; set; }
    public DateTime Since { get; set; }
    public int Tries { get; set; }
    /// <summary>Since when the courier says that it does not know that conversation. Not written down.</summary>
    internal DateTime? Unknown { get; set; }
}

/// <summary>
/// Tells a conversation, without a model, that a message reached nobody or has no answer. On disk until it goes out, so neither a restart nor a courier
/// that is off makes it disappear.
/// </summary>
internal sealed class Notices
{
    private readonly string _file;
    private readonly Store _store;
    private readonly List<Notice> _items;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTime> _told = [];
    private Task _loop = Task.CompletedTask;
    /// <summary>What is here is ahead of what is on disk, and is written again at that time. The loop does not end like this.</summary>
    private DateTime? _unsaved;

    /// <summary>Sends it as the answer to that message. False: refused for good. It throws when it is worth trying again.</summary>
    internal required Func<string, string, Task<bool>> Send { get; init; }
    /// <summary>How many programs already took a message. Null when it cannot be known.</summary>
    internal Func<string, Task<int?>> Readers { get; init; } = _ => Task.FromResult<int?>(null);
    /// <summary>How long another program has to take a message.</summary>
    internal TimeSpan Grace { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>
    /// The same thing is not said again to the same conversation for this long: enough for what is sent all at once. Longer than that, the reaction of the courier would be
    /// alone on the message, and look like somebody has it.
    /// </summary>
    internal TimeSpan Again { get; init; } = TimeSpan.FromMinutes(1);
    internal TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>For how long the courier may not know a conversation before that is for good.</summary>
    internal TimeSpan UnknownFor { get; init; } = Courier.Starting;

    public Notices(Store store)
    {
        (_store, _file) = (store, store.PathOf("notices.json"));
        _items = Store.Read(_file, FileJson.Default.ListNotice);
    }

    /// <summary>
    /// On disk before this returns, or it throws and nothing of it stays here. With <paramref name="anyway"/>, for whoever will not say it again, it goes
    /// out even if it cannot be written now.
    /// </summary>
    internal void Add(string id, string from, string text, string? unlessRead = null, bool anyway = false, TimeSpan after = default)
    {
        lock (_lock)
        {
            if (_items.Any(n => n.Id == id && n.Text == text)) return;
            var now = DateTime.UtcNow;
            var n = new Notice { Id = id, From = from, Text = text, UnlessRead = unlessRead is not null, Why = unlessRead, Since = now, Due = unlessRead is not null ? now + Grace : now + after };
            _items.Add(n);
            if (anyway) SaveOrLater();
            else try { Save(); } catch { _items.Remove(n); throw; }
        }
        Wake();
    }

    /// <summary>What was still to be said about these is no longer true.</summary>
    internal void Drop(IEnumerable<string> ids) { lock (_lock) if (_items.RemoveAll(n => ids.Contains(n.Id)) > 0) SaveOrLater(); }

    internal void Wake() { lock (_lock) if (_loop.IsCompleted && (_items.Count > 0 || _unsaved is not null)) _loop = Task.Run(Work); }

    private async Task Work()
    {
        while (true)
            try { if (!await Next()) return; }
            // Whatever happens, this does not end while someone waits to be told.
            catch (Exception e) { _store.LogOnce("notices", e); await Task.Delay(Retry); }
    }

    /// <summary>The one that is due first. False when nothing is left.</summary>
    private async Task<bool> Next()
    {
        Notice? n;
        lock (_lock)
        {
            if (_unsaved <= DateTime.UtcNow) SaveOrLater();
            if (_items.Count == 0 && _unsaved is null) { _loop = Task.CompletedTask; return false; }
            n = _items.MinBy(x => x.Due);
        }
        // In short steps: one that is due sooner may arrive meanwhile.
        if (((n?.Due ?? _unsaved) - DateTime.UtcNow) is { } left && left > TimeSpan.Zero) { await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1)); return true; }
        if (n is null) return true;
        var over = true;
        try { await Say(n); }
        catch (Exception e)
        {
            n.Unknown = e is CourierUnknown ? n.Unknown ?? DateTime.UtcNow : null;
            var gone = DateTime.UtcNow - n.Unknown >= UnknownFor;
            over = gone || DateTime.UtcNow - n.Since > TimeSpan.FromDays(1);
            n.Due = DateTime.UtcNow + TimeSpan.FromTicks(Math.Min(Retry.Ticks << Math.Min(n.Tries++, 10), TimeSpan.FromMinutes(10).Ticks));
            if (over) _store.Trail.Put(n.Id, n.From, "untold", null, gone ? "the courier does not know this conversation" : "the notice did not go out in a day");
            if (over || n.Tries == 1) _store.Log($"notice about {n.Id}: {(over ? "given up" : "not sent yet")}: {e.Message}");
        }
        lock (_lock) { if (over) _items.Remove(n); SaveOrLater(); }
        return true;
    }

    private async Task Say(Notice n)
    {
        if (n.UnlessRead)
        {
            var readers = await Readers(n.Id);
            if (readers > 0)
            {
                // An agent of here already wrote its own steps.
                if (!_store.Trail.Last(n.Id, 1).Any(s => s.Who is not null && s.What != "received")) _store.Trail.Put(n.Id, n.From, "read", "another program");
                return;
            }
            if (n.Why is { } why) { _store.Trail.Put(n.Id, n.From, "dropped", null, why); n.Why = null; } // once, even if the notice has to be tried again
            if (readers is null) { _store.Trail.Put(n.Id, n.From, "untold", null, "this courier cannot say whether another program took it"); return; }
        }
        var key = n.From + "\n" + n.Text;
        if (_told.TryGetValue(key, out var t) && DateTime.UtcNow - t < Again) { _store.Trail.Put(n.Id, n.From, "untold", null, "the same was said there a moment ago"); return; }
        var sent = await Send(n.Id, n.Text);
        if (sent) _told[key] = DateTime.UtcNow;
        _store.Trail.Put(n.Id, n.From, sent ? "told" : "untold", null, sent ? null : "the courier refused the notice");
    }

    private void Save() { Store.Write(_file, _items, FileJson.Default.ListNotice); _unsaved = null; }

    /// <summary>For what already happened: it is written as soon as it can be. Under the lock.</summary>
    private void SaveOrLater()
    {
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unsaved = DateTime.UtcNow + Retry; _store.LogOnce("notices.json", e); Wake(); }
    }

    // ---------------------------------------------------------------- what it says

    internal static string Held => Texts.T("📎 I kept what you forwarded, but nobody acts on it alone: the words are of someone else. Write or record here what you want done with it, and it goes along with your message.",
        "📎 Guardei o que você encaminhou, mas ninguém age só com isso: as palavras são de outra pessoa. Escreva ou grave aqui o que você quer, e o que foi encaminhado vai junto com a sua mensagem.");
    internal static string Forwarded => Texts.T("⚠️ No agent read this: only the owner can forward a message to an agent. Write what you need in a message of yours.",
        "⚠️ Nenhum agente leu isto: só o dono pode encaminhar mensagem para um agente. Escreva o que você precisa numa mensagem sua.");
    internal static string Uncertain => Texts.T("⚠️ No agent read this: I could not confirm who wrote it, which happens with an edited message. Send it again as a new message.",
        "⚠️ Nenhum agente leu isto: não consegui confirmar quem escreveu, o que acontece com mensagem editada. Mande de novo, como mensagem nova.");
    internal static string Unreadable => Texts.T("⚠️ This message could not be opened here, so no agent read it. Please send it again.", "⚠️ Não consegui abrir esta mensagem aqui, então nenhum agente leu. Mande de novo, por favor.");
    internal static string Nobody => Texts.T("⚠️ No agent read this message: no agent is connected to this conversation. The owner can connect one in Agent Tray, in Conversations.",
        "⚠️ Nenhum agente leu esta mensagem: não há agente ligado a esta conversa. O dono pode ligar um no Agent Tray, em Conversas.");
    internal static string Gone => Texts.T("⚠️ No agent read this message: the one connected to this conversation no longer exists. The owner can choose another in Agent Tray, in Conversations.",
        "⚠️ Nenhum agente leu esta mensagem: o que estava ligado a esta conversa não existe mais. O dono pode escolher outro no Agent Tray, em Conversas.");
    internal static string Off(string name) => Texts.T($"⚠️ No agent read this message: {name} is turned off.", $"⚠️ Nenhum agente leu esta mensagem: {name} está desligado.");
    internal static string Broken(string name) => Texts.T($"⚠️ Your message is kept, but {name} cannot work: there is a mistake in its settings. The owner has to correct it in Agent Tray.",
        $"⚠️ Sua mensagem está guardada, mas {name} não consegue trabalhar: há um erro na configuração. O dono precisa corrigir no Agent Tray.");
    internal static string OnlyOrders => Texts.T("⚠️ This message was not delivered: only who may give orders writes to the terminal that answers this conversation.",
        "⚠️ Esta mensagem não foi entregue: só quem pode dar ordens escreve para o terminal que atende esta conversa.");
    internal static string NotDelivered => Texts.T("⚠️ I tried and could not deliver this message to the agent. Please send it again; if it happens again, the owner has to look at the computer.",
        "⚠️ Tentei e não consegui entregar esta mensagem ao agente. Mande de novo, por favor; se repetir, o dono precisa olhar o computador.");
    internal static string NoAnswer => Texts.T("⚠️ The agent read this message and ended without an answer, even after a reminder. If you still need it, ask again.",
        "⚠️ O agente leu esta mensagem e terminou sem responder, mesmo depois de um lembrete. Se ainda precisa, peça de novo.");
    internal static string Stopped => Texts.T("⏹️ The agent was stopped before it finished this. If you still need it, ask again.", "⏹️ O agente foi interrompido antes de terminar isto. Se ainda precisa, peça de novo.");
    internal static string Renewed => Texts.T("🔄 Our conversation got too full, so I started a new one and I am doing this request again. I no longer remember what we said before: if I need any of it, I will ask.",
        "🔄 Nossa conversa ficou cheia demais, então comecei uma nova e estou refazendo este pedido. Não lembro mais do que falamos antes: se eu precisar de algo, pergunto.");
    internal static string Refused => Texts.T("⚠️ The agent finished, but its answer could not be sent here. The owner can see it on the computer.", "⚠️ O agente terminou, mas a resposta não pôde ser enviada aqui. O dono pode ver no computador.");
}

/// <summary>Shows on the message itself how far it got: 👀 an agent read it, ✅ it finished. In order, and never in the way of the work.</summary>
internal sealed partial class Marks(Func<string, string[], Task> put, Store store)
{
    internal const string Read = "read", Done = "done";
    private readonly Lock _lock = new();
    private Task _last = Task.CompletedTask;

    [GeneratedRegex("^[0-9]{13}-[0-9a-f]{16}$")] private static partial Regex Id();

    internal void Put(string state, IEnumerable<string> ids)
    {
        string[] mine = [.. ids.Where(i => Id().IsMatch(i)).Distinct()];
        if (mine.Length == 0) return;
        lock (_lock) _last = _last.ContinueWith(_ => Send(state, mine), TaskScheduler.Default).Unwrap();
    }

    private async Task Send(string state, string[] ids)
    {
        for (var i = 0; ; i++)
            try { await put(state, ids); return; }
            catch (Exception e)
            {
                if (i == 2 || e is CourierRefused) { store.Log($"mark {state} on {string.Join(", ", ids)}: {e.Message}"); return; }
                await Task.Delay(TimeSpan.FromSeconds(1 + i * 4));
            }
    }
}
