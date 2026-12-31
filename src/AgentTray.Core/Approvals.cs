using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What the courier did with a text: read it and will not send it, keeps it to send later, or sent it.</summary>
internal enum Handover { Refused, Later, Sent }

/// <summary>Something stopped until the owner says yes or no.</summary>
internal sealed class Approval
{
    public required string Id { get; init; }
    public required string Who { get; init; }
    /// <summary>Who is behind what an agent asks for. Empty when it is not known.</summary>
    public string From { get; init; } = "";
    /// <summary>False when the owner did not see all of it here: nobody says yes to what they did not see.</summary>
    public bool CanAllow { get; set; }
    /// <summary>Since when all of it is in the conversation. Null while its parts go out: a yes to the first one is not a yes to the rest.</summary>
    public DateTimeOffset? Whole { get; set; } = DateTimeOffset.MinValue;
    /// <summary>It also waits on a screen. What an agent asks for does not: what cannot be approved here is refused at once.</summary>
    public required bool OnScreen { get; init; }
    /// <summary>Carries the decision out. Null when it worked, or why it did not.</summary>
    public required Func<bool, Task<string?>> Give { get; init; }
}

/// <summary>
/// Asks the owner, in one conversation, for what an agent or a terminal needs approval for, and takes the answer from there. Each request has a name that
/// the answer has to say, or it has to quote the request; the name is good for one answer. Only who the courier says is the owner decides.
/// </summary>
internal sealed partial class Approvals(Store store)
{
    /// <summary>Where the requests go, or null when this is off.</summary>
    internal required Func<ApprovalConfig?> Where { get; init; }
    /// <summary>Project that signs it, message it answers (null: a new one), text, and whether it breaks the quiet hours. It throws when it did not go out.</summary>
    internal required Func<string, string?, string, bool, Task<Handover>> Send { get; init; }
    internal Func<LiveSession, string> NameOf { get; init; } = l => l.Name ?? l.Folder;
    internal Func<LiveSession, string> Screen { get; init; } = _ => "";
    /// <summary>The same terminal now, or null when it ended.</summary>
    internal Func<LiveSession, LiveSession?> Look { get; init; } = _ => null;
    internal Func<LiveSession, string, bool, bool> Press { get; init; } = (_, _, _) => false;
    /// <summary>Whoever is at the computer answers there before this.</summary>
    internal TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long an agent waits for the answer.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(30);
    private const int Longest = 4000, Part = 800; // with what goes around it, less than the 1500 of a notice

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Approval> _open = [];
    private readonly HashSet<string> _used = [];
    private readonly Queue<string> _seen = new();

    /// <summary>Three consonants and a digit: easy to type, and never a word.</summary>
    [GeneratedRegex(@"^(?:(?<word>[a-z]+)\s*)?(?:(?:pedido|request)\s+)?(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])?$")] private static partial Regex Words();
    [GeneratedRegex(@" (?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])$")] private static partial Regex Project();
    private static readonly string[] Yes = ["aprovar", "aprovo", "aprova", "aprove", "aprovado", "approve", "approved", "allow", "sim", "yes", "ok", "pode", "liberar", "libero", "libera"];
    private static readonly string[] No = ["negar", "nego", "nega", "negue", "negado", "recusar", "recuso", "deny", "denied", "nao", "no"];

    private Approval Add(string who, bool canAllow, bool onScreen, Func<bool, Task<string?>> give, string from = "")
    {
        static string Line(string text, int max) => Agent.Short(Secrets.Hide(Clean(text)).ReplaceLineEndings(" "), max);
        const string letters = "bcdfghjkmnpqrstvwxz";
        lock (_lock)
        {
            string id;
            do id = string.Concat(Enumerable.Range(0, 3).Select(_ => letters[Random.Shared.Next(letters.Length)])) + Random.Shared.Next(2, 10); while (!_used.Add(id));
            return _open[id] = new() { Id = id, Who = Line(who, 80), From = Line(from, 100), CanAllow = canAllow, OnScreen = onScreen, Give = give };
        }
    }

    private bool Remove(Approval? a) { lock (_lock) return a is not null && _open.Remove(a.Id); }
    internal int Count { get { lock (_lock) return _open.Count; } }

    // ---------------------------------------------------------------- asking

    /// <summary>What a person reads is what is there: nothing invisible, nothing that WhatsApp would draw in another way.</summary>
    private static string Clean(string text) => string.Concat(text.ReplaceLineEndings("\n").Replace("```", "'''").EnumerateRunes().Select(r =>
        r.Value is not ('\n' or Secrets.Broken or Secrets.Hidden) && Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse ? "·" : r.ToString()));

    private const string Private = "The request has a part that looks like a password or personal data, which could not be shown to the owner. It was not approved. "
        + "Ask again without that part in the command: let the program read the password from a file or a variable that already exists, or use a short hash. If that is not possible, tell the owner what you need.";
    private const string TooLong = "The request is too long to be shown to the owner. It was not approved.";
    private const string Partly = "Only a part of the request reached the owner. It was not approved. Ask again in a shorter form, or later.";

    /// <summary>What sets the permissions or the rules of an agent, here or in its CLI: whoever writes there may do more from then on.</summary>
    [GeneratedRegex(@"(?<![\w.-])(?:agent\.json|granted\.json|\.(?:claude|codex|gemini|grok|qwen)[\\/]+(?:settings[\w.-]*\.json|config\.toml|hooks(?:\.json|[\\/]+[^\s""'`]*)?)|\.(?:git[\\/]+hooks|husky)(?:[\\/]+[^\s""'`]*)?|hooks\.json|[\w.-]*mcp[\w.-]*\.json|opencode\.jsonc?|(?:CLAUDE|AGENTS|GEMINI|QWEN)(?:\.\w+)*\.md)(?![\w-])", RegexOptions.IgnoreCase)] private static partial Regex Rules();
    [GeneratedRegex(@"^(?:Write|Edit|MultiEdit|NotebookEdit)\n|Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) ")] private static partial Regex Edits();
    [GeneratedRegex(@"^(?:Read|Grep|Glob|LS|NotebookRead)\n")] private static partial Regex Reads();

    /// <summary>The content of a file is not shown, so a change in one that gives power is said out loud. Null when it is about none of them.</summary>
    internal static string? Careful(string what)
    {
        what = what.ReplaceLineEndings("\n").Replace(Secrets.Broken.ToString(), "");
        if (Reads().IsMatch(what) || Rules().Match(what) is not { Success: true } m) return null;
        var file = Agent.Short(Secrets.Hide(Clean(m.Value)), 60);
        return Edits().IsMatch(what) ? Texts.T($"⚠️ *Careful*: this changes {file}, which sets what an agent may do or the rules it follows.", $"⚠️ *Atenção*: isto muda {file}, que define o que um agente pode fazer ou as regras que ele segue.")
            : Texts.T($"⚠️ *Careful*: this mentions {file}, which sets what an agent may do or the rules it follows.", $"⚠️ *Atenção*: isto cita {file}, que define o que um agente pode fazer ou as regras que ele segue.");
    }

    /// <summary>Shows it to the owner. Null when they may say yes to it from there; otherwise why not, for an agent.</summary>
    private async Task<string?> Tell(Approval a, string what, bool now)
    {
        var body = Secrets.Hide(Clean(what), out var hidden).Trim();
        // What was hidden may be a command that only looks like a password, so there is no yes to it from here.
        if (hidden) a.CanAllow = false;
        var tooLong = body.Length > Longest;
        if (tooLong) (body, a.CanAllow) = (Agent.Short(body, Part), false);
        var held = false; // a part of it did not go out, or waits for its time
        var project = $"{Texts.T("request", "pedido")} {a.Id}";
        var head = Texts.T($"✋ *{a.Who}* needs your approval:", $"✋ *{a.Who}* precisa da sua aprovação:") + (a.From.Length > 0 ? Texts.T($"\nAsked by: {a.From}", $"\nQuem pediu: {a.From}") : "") + (Careful(what) is { } careful ? "\n" + careful : "");
        string Missing() => a.OnScreen ? Texts.T($"Not all of it went out, so from here it can only be denied: *deny {a.Id}*. To approve, use the computer.", $"Nem tudo saiu, então daqui só dá para negar: *negar {a.Id}*. Para aprovar, use o computador.")
            : Texts.T("It was refused without waiting for you: not all of it could be shown here. The agent was told. There is nothing to answer.", "Foi recusado sem esperar por você: nem tudo pôde aparecer aqui. O agente foi avisado. Não precisa responder.");
        string Foot() => a.CanAllow ? Texts.T($"Answer *approve {a.Id}* or *deny {a.Id}*, or quote this message with yes or no.", $"Responda *aprovar {a.Id}* ou *negar {a.Id}*, ou cite esta mensagem com sim ou não.")
            : !a.OnScreen ? held && !hidden ? Missing() : hidden ? Texts.T("It was refused without waiting for you: a part of it is hidden here, because it looks like a password or personal data. The agent was told and may ask in another way. There is nothing to answer.",
                    "Foi recusado sem esperar por você: uma parte está oculta aqui, porque parece senha ou dado pessoal. O agente foi avisado e pode pedir de outro jeito. Não precisa responder.")
                : Texts.T("It was refused without waiting for you: it is too long to be shown here in full. The agent was told. There is nothing to answer.", "Foi recusado sem esperar por você: é longo demais para aparecer inteiro aqui. O agente foi avisado. Não precisa responder.")
            : held ? Missing()
            : hidden ? Texts.T($"A part of it is hidden here, because it looks like a password or personal data, so from here it can only be denied: *deny {a.Id}*. To approve, see it on the computer.",
                $"Uma parte está oculta aqui, porque parece senha ou dado pessoal, então daqui só dá para negar: *negar {a.Id}*. Para aprovar, veja no computador.")
            : Texts.T($"It does not fit here in full, so from here it can only be denied: *deny {a.Id}*. To approve, use the computer.", $"Não coube inteiro aqui, então daqui só dá para negar: *negar {a.Id}*. Para aprovar, use o computador.");
        var parts = Courier.Split(body, Part);
        // Whoever knows the name of one that fits a message saw all of it. Of one in parts, only after the last of them.
        if (parts.Count > 1) lock (_lock) a.Whole = null;
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) lock (_lock) if (!_open.ContainsKey(a.Id)) return null; // denied already: nobody needs the rest
            var text = $"{(i == 0 ? head + "\n" : "")}```{parts[i]}```{(i == parts.Count - 1 ? "\n" + Foot() : $"\n({i + 1}/{parts.Count})")}";
            Handover how;
            try { how = await Send(project, null, text, now); }
            catch (Exception e) when (i > 0 && e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                store.Log($"approval {a.Id}: part {i + 1} of {parts.Count} did not go out: {e.Message}");
                lock (_lock) a.CanAllow = false;
                await Send(project, null, $"{head}\n{Missing()}", now); // if not even this goes, the request ends here
                return hidden ? Private : Partly;
            }
            if (how == Handover.Sent || how == Handover.Later && parts.Count == 1) continue;
            var could = a.CanAllow;
            lock (_lock) a.CanAllow = false;
            if (how == Handover.Later)
            {
                held = true;
                if (i < parts.Count - 1 || !could) continue; // the last part says it
                try { await Send(project, null, $"{head}\n{Missing()}", now); }
                catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { store.Log($"approval {a.Id}: {e.Message}"); }
                continue;
            }
            var why = Texts.T("What it asks is not shown here: it seems to have a password or personal data.", "O que ele pede não aparece aqui: parece ter senha ou dado pessoal.");
            var then = a.OnScreen ? Texts.T($"See it on the computer, or answer *deny {a.Id}*.", $"Veja no computador, ou responda *negar {a.Id}*.")
                : Texts.T("It was refused without waiting for you, and the agent was told. There is nothing to answer.", "Foi recusado sem esperar por você, e o agente foi avisado. Não precisa responder.");
            await Send(project, null, $"{head}\n{why} {then}", now);
            return Private;
        }
        if (parts.Count > 1 && !held) lock (_lock) a.Whole = DateTimeOffset.UtcNow;
        return hidden ? Private : tooLong ? TooLong : held ? Partly : null;
    }

    /// <summary>Waits for the decision about something an agent asked for. Null: the owner said yes. Otherwise, what to tell the agent.</summary>
    internal async Task<string?> Ask(string who, string what, CancellationToken end, string from = "")
    {
        var decided = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Add(who, true, false, yes => Task.FromResult(decided.TrySetResult(yes) ? null : Gone), from);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(end);
        limit.CancelAfter(Patience);
        try
        {
            // Nobody has this one on a screen: what cannot be shown in the conversation cannot be approved anywhere.
            if (await Tell(a, what, true) is { } why) return why;
            return await decided.Task.WaitAsync(limit.Token) ? null : "The owner said no.";
        }
        catch (OperationCanceledException) { return "The owner did not answer in time. It was not approved."; }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            store.Log($"approval of {who}: {e.Message}");
            return "The owner could not be reached. It was not approved.";
        }
        finally { Remove(a); }
    }

    // ---------------------------------------------------------------- terminals

    private sealed class Stopped
    {
        public required LiveSession Session { get; init; }
        public required long At { get; init; }
        public DateTime Next { get; set; }
        /// <summary>The question the owner already heard about; empty for one that can only be seen there.</summary>
        public string? Told { get; set; }
        public int Times { get; set; }
        public Approval? Open { get; set; }
    }

    private readonly Dictionary<int, Stopped> _stopped = [];
    private readonly SemaphoreSlim _watching = new(1);

    /// <summary>Called at each round with the terminals that are open.</summary>
    internal async Task Watch(IReadOnlyList<LiveSession> live)
    {
        if (!_watching.Wait(0)) return;
        try
        {
            var waiting = Where() is null ? [] : live.Where(l => l is { Status: "waiting", Remote: null }).ToList();
            foreach (var (pid, s) in _stopped.ToList())
                if (!waiting.Any(l => l.Pid == pid && l.Started == s.Session.Started && l.StatusAt == s.At)) { Remove(s.Open); _stopped.Remove(pid); }
            foreach (var l in waiting)
            {
                if (!_stopped.TryGetValue(l.Pid, out var s)) _stopped[l.Pid] = s = new() { Session = l, At = l.StatusAt, Next = DateTime.UtcNow + Grace };
                if (DateTime.UtcNow < s.Next || s.Times >= 5) continue;
                var q = ScreenQuestion.Read(Screen(l));
                if (s.Told is not null && (q is null || q.Print == s.Told)) continue;
                Remove(s.Open);
                s.Open = null;
                s.Told = q?.Print ?? ""; // before it goes: an answer may come while it does, and change this
                try
                {
                    if (q is null) await Send(Texts.T("approvals", "aprovacoes"), null, Texts.T($"⏸️ *{NameOf(l)}* is stopped at a question that has to be answered on the computer.", $"⏸️ *{NameOf(l)}* está parado numa pergunta que precisa ser respondida no computador."), false);
                    else
                    {
                        var (at, print) = (s.At, q.Print);
                        s.Open = Add(NameOf(l), q.CanAllow, true, yes => Task.Run(() =>
                        {
                            // The moment it stopped tells two equal questions apart.
                            if (Look(l) is { Status: "waiting" } now && now.StatusAt == at && Press(l, print, yes)) return null;
                            (s.Told, s.Next) = (null, DateTime.UtcNow); // if it still waits, it asks again, with another name
                            return Gone;
                        }));
                        await Tell(s.Open, q.Text, false);
                    }
                    s.Times++;
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
                {
                    Remove(s.Open);
                    (s.Told, s.Next) = (null, DateTime.UtcNow.AddMinutes(1));
                    store.Log($"approval of a terminal: {e.Message}");
                }
            }
        }
        finally { _watching.Release(); }
    }

    // ---------------------------------------------------------------- answers

    private static string Gone => Texts.T("This request is no longer open: it was already answered, it changed or it took too long. Nothing was pressed.", "Esse pedido não está mais aberto: já foi respondido, mudou ou passou do prazo. Nada foi apertado.");

    private static string Plain(string text) => string.Concat(text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Replace("*", "").Trim(' ', '.', '!', '"', '\n');

    /// <summary>True when the message was about an approval, so that no agent gets it. The same message may come by two listeners.</summary>
    internal bool Take(Incoming m)
    {
        if (Where() is not { } w || m.Conversation != w.Conversation || m.Account != w.Account) return false;
        var quoted = m.For == Signature && Project().Match(m.Project ?? "") is { Success: true } p ? p.Groups["id"].Value : null;
        var said = Words().Match(Plain(m.Words));
        var (word, typed) = (said.Groups["word"].Value, said.Groups["id"].Value);
        bool? yes = Yes.Contains(word) ? true : No.Contains(word) ? false : null;
        if (quoted is null && (typed.Length == 0 || yes is null)) return false;
        if (yes is null && m.Authority != "owner") return false;
        lock (_lock)
        {
            if (_seen.Contains(m.Message.Id)) return true;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        if (m.Authority is null) return true; // forwarded, or nobody knows who
        _ = Task.Run(async () =>
        {
            try { await Send(Texts.T("approvals", "aprovacoes"), m.Message.Id, await Decide(m.Authority, yes, typed, quoted, WrittenAt(m.Message)), true); }
            catch (Exception e) { store.Log($"approval: {e.Message}"); }
        });
        return true;
    }

    /// <summary>Who signs the requests, so that an answer that quotes one is known.</summary>
    internal const string Signature = "Agent Tray";

    /// <summary>
    /// When the person wrote it, by the clock of this computer: the courier says it when the message took long to arrive. Otherwise it is when it arrived,
    /// which begins the id. What was heard late, or again, does not count as written now.
    /// </summary>
    internal static DateTimeOffset WrittenAt(QueuedMessage m)
    {
        var at = m.Id.Split('-')[0] is { Length: 13 } ms && long.TryParse(ms, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? DateTimeOffset.FromUnixTimeMilliseconds(n) : m.At;
        using var j = JsonDocument.Parse(m.Text);
        return j.RootElement.TryGetProperty("written", out var w) && w.ValueKind == JsonValueKind.String
            && DateTime.TryParseExact(w.GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var written) && written < at ? written : at;
    }

    private async Task<string> Decide(string authority, bool? yes, string typed, string? quoted, DateTimeOffset written)
    {
        if (authority != "owner") return Texts.T("Only the owner approves or denies. The request is still waiting.", "Só o dono aprova ou nega. O pedido continua esperando.");
        var id = typed.Length > 0 ? typed : quoted!;
        if (yes is null || quoted is not null && quoted != id) return Texts.T($"I did not understand, and nothing was done. Answer *approve {quoted}* or *deny {quoted}*.", $"Não entendi, e nada foi feito. Responda *aprovar {quoted}* ou *negar {quoted}*.");
        Approval? a;
        lock (_lock)
        {
            if (!_open.TryGetValue(id, out a)) return Gone;
            if (yes == true && !a.CanAllow) return a.OnScreen
                ? Texts.T($"This one can only be approved on the computer, because it was not shown here in full. To deny: *deny {id}*.", $"Esse só pode ser aprovado no computador, porque não apareceu inteiro aqui. Para negar: *negar {id}*.")
                : Texts.T("This one cannot be approved, because it was not shown here in full. The agent is told.", "Esse não pode ser aprovado, porque não apareceu inteiro aqui. O agente é avisado.");
            if (yes == true && !(written >= a.Whole)) return Texts.T($"Not all of this request was here when you answered, so nothing was done. Read it to the end, and then answer *approve {id}* or *deny {id}*.",
                $"Esse pedido ainda não tinha chegado inteiro quando você respondeu, então nada foi feito. Leia até o fim e então responda *aprovar {id}* ou *negar {id}*.");
            _open.Remove(id); // one answer, even if two arrive together
        }
        if (await a.Give(yes.Value) is { } why) return why;
        store.Log($"approval {id}: {(yes.Value ? "yes" : "no")}");
        return yes.Value ? Texts.T($"✅ Approved: {a.Who} ({id})", $"✅ Aprovado: {a.Who} ({id})") : Texts.T($"🚫 Denied: {a.Who} ({id})", $"🚫 Negado: {a.Who} ({id})");
    }
}
