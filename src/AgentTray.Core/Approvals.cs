using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What the courier did with a text: read it and will not send it, keeps it to send later, or sent it.</summary>
internal enum Handover { Refused, Later, Sent }

/// <summary>Something stopped until the owner says yes or no.</summary>
internal sealed class Approval
{
    public required string Id { get; set; }
    public required string Who { get; init; }
    /// <summary>Who is behind what an agent asks for. Empty when it is not known.</summary>
    public string From { get; init; } = "";
    /// <summary>False when the owner did not see all of it here: nobody says yes to what they did not see.</summary>
    public bool CanAllow { get; set; }
    /// <summary>
    /// For one that takes several messages, the name that all of them have but the last one. It is only good for a no: whoever knows the name that approves
    /// had the last message in front of them.
    /// </summary>
    public string? OnlyNo { get; set; }
    /// <summary>It also waits on a screen. What an agent asks for does not: what cannot be approved here is refused at once.</summary>
    public required bool OnScreen { get; init; }
    /// <summary>Carries the decision out. Null when it worked, or why it did not.</summary>
    public required Func<bool, Task<string?>> Give { get; init; }
    /// <summary>The answers that also decide what was not asked yet, in the words of the program, and what carries one out, from 1.</summary>
    public List<string> Reach { get; set; } = [];
    public Func<int, Task<string?>>? Always { get; init; }
    /// <summary>For a question with a list: carries out the option, from 1, or 0 to leave it. Then a yes or a no is not an answer.</summary>
    public Func<int, Task<string?>>? Pick { get; init; }
    /// <summary>More than one option may be chosen, and the answer has all of them.</summary>
    public bool Several { get; init; }
    /// <summary>Answers in words, when that is as good as an option.</summary>
    public Func<QueuedMessage, string, Task<string?>>? Words { get; set; }
    /// <summary>The options that may be chosen from here, with what they say. A permission has them too: the yes, the ones that last, and the no.</summary>
    public Dictionary<int, string> Options { get; init; } = [];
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
    /// <summary>The same for a new message with buttons: what each one shows, and the answer that touching it writes. Null when there are none.</summary>
    internal Func<string, string, bool, IReadOnlyList<(string Label, string Answer)>, Task<Handover>>? SendButtons { get; init; }
    private Task<Handover> Touch(string project, string text, bool now, List<(string, string)> buttons) => buttons.Count > 0 && SendButtons is not null ? SendButtons(project, text, now, buttons) : Send(project, null, text, now);
    internal Func<LiveSession, string> NameOf { get; init; } = l => l.Name ?? l.Folder;
    internal Func<LiveSession, string> Screen { get; init; } = _ => "";
    /// <summary>The same terminal now, or null when it ended.</summary>
    internal Func<LiveSession, LiveSession?> Look { get; init; } = _ => null;
    internal Func<LiveSession, string, bool, bool> Press { get; init; } = (_, _, _) => false;
    internal Func<LiveSession, string, int, bool> Choose { get; init; } = (_, _, _) => false;
    /// <summary>What to explain in the question of copying a conversation to another account. Null for any other.</summary>
    internal Func<LiveSession, ScreenChoice, string?> Copying { get; init; } = (_, _) => null;
    /// <summary>Gives the lasting yes with that number, as <see cref="Press"/>.</summary>
    internal Func<LiveSession, string, int, bool> Always { get; init; } = (_, _, _) => false;
    /// <summary>What the terminal asked to do and is still waiting, in full: the screen may show only a part.</summary>
    internal Func<LiveSession, List<PendingCall>> Calls { get; init; } = _ => [];
    /// <summary>Types a message of the owner in the terminal, when it is free. Null when no message can be typed in any.</summary>
    internal Action<LiveSession, QueuedMessage>? Deliver { get; init; }
    /// <summary>Project that signs it, the file, and its caption: for what is too long for messages. Null when files cannot be sent.</summary>
    internal Func<string, string, string, bool, Task<Handover>>? SendFile { get; init; }
    /// <summary>Answers a message in the conversation it came from, when that is not the one of the approvals.</summary>
    internal Func<Incoming, string, Task>? Reply { get; init; }
    /// <summary>Whoever is at the computer answers there before this.</summary>
    internal TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long an agent waits for the answer.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(30);
    private const int Longest = 4000, Part = 800, Most = 500_000; // a part with what goes around it is less than the 1500 of a notice

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Approval> _open = [];
    private readonly HashSet<string> _used = [];
    private readonly Queue<string> _seen = new();

    /// <summary>Three consonants and a digit: easy to type, and never a word.</summary>
    [GeneratedRegex(@"^(?:(?<word>[a-z]+)\s*)?(?:(?:pedido|request)\s+)?(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])?$")] private static partial Regex Words();
    [GeneratedRegex(@" (?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])$")] private static partial Regex Quoted();
    /// <summary>A yes that lasts, before the name of the request or alone: `sempre`, `permitir sempre 2`.</summary>
    [GeneratedRegex(@"^(?:(?:pedido|request)\s+)?(?:(?:aprovar|aprovo|aprova|permitir|permita|pode|sim|yes|allow|approve|ok)[\s,]+)?(?:sempre|always)(?:\s+(?:permitir|aprovar|pode|sim|allow|approve))?(?:\s+(?<which>[1-9]))?(?:\s+(?:(?:pedido|request)\s+)?(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])(?:\s+(?<which>[1-9]))?)?$")] private static partial Regex Forever();
    private static readonly string[] Yes = ["aprovar", "aprovo", "aprova", "aprove", "aprovado", "approve", "approved", "allow", "sim", "yes", "ok", "pode", "liberar", "libero", "libera"];
    private static readonly string[] No = ["negar", "nego", "nega", "negue", "negado", "recusar", "recuso", "deny", "denied", "nao", "no"];

    private Approval Add(string who, bool canAllow, bool onScreen, Func<bool, Task<string?>> give, string from = "", List<string>? reach = null, Func<int, Task<string?>>? always = null)
    {
        static string Line(string text, int max) => Agent.Short(Apart(Secrets.Hide(Clean(text))).ReplaceLineEndings(" "), max);
        lock (_lock)
        {
            var id = NewName();
            return _open[id] = new() { Id = id, Who = Line(who, 80), From = Line(from, 100), CanAllow = canAllow, OnScreen = onScreen, Give = give, Always = always, Reach = reach ?? [] };
        }
    }

    /// <summary>Under the lock.</summary>
    private string NewName()
    {
        const string letters = "bcdfghjkmnpqrstvwxz";
        string id;
        do id = string.Concat(Enumerable.Range(0, 3).Select(_ => letters[Random.Shared.Next(letters.Length)])) + Random.Shared.Next(2, 10); while (!_used.Add(id));
        return id;
    }

    /// <summary>A name for something else that is asked in the same conversation.</summary>
    internal string Reserve() { lock (_lock) return NewName(); }

    /// <summary>Under the lock. False when it was not open anymore.</summary>
    private bool Drop(Approval a) { if (a.OnlyNo is { } no) _open.Remove(no); return _open.Remove(a.Id); }

    private void Remove(Approval? a)
    {
        if (a is null) return;
        lock (_lock)
        {
            _open.Remove(a.Id);
            if (a.OnlyNo is { } no) _open.Remove(no);
        }
    }

    /// <summary>The numbers of a permission that may be said yes to from here. Without that, only the word for a no is an answer.</summary>
    private static void Number(Approval a)
    {
        a.Options.Clear();
        if (!a.CanAllow) return;
        a.Options[1] = Texts.T("approve", "aprovar");
        foreach (var r in a.Reach) a.Options[a.Options.Count + 1] = r;
        a.Options[a.Options.Count + 1] = Texts.T("deny", "negar");
    }

    /// <summary>The open ones, for the panel.</summary>
    internal List<(string Id, string Who)> Open { get { lock (_lock) return [.. _open.Values.Distinct().Select(a => (a.OnlyNo ?? a.Id, a.Who))]; } }
    internal int Count { get { lock (_lock) return _open.Values.Distinct().Count(); } }

    // ---------------------------------------------------------------- asking

    /// <summary>What a person reads is what is there: nothing invisible.</summary>
    internal static string Clean(string text) => string.Concat(text.ReplaceLineEndings("\n").EnumerateRunes().Select(r =>
        r.Value is not ('\n' or Secrets.Broken or Secrets.Hidden) && Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse ? "·" : r.ToString()));

    private const string Private = "The request has a part that looks like a password or personal data, which could not be shown to the owner. It was not approved. "
        + "Ask again without that part in the command: let the program read the password from a file or a variable that already exists, or use a short hash. If that is not possible, tell the owner what you need.";
    private const string TooLong = "The request is too long to be shown to the owner. It was not approved.";
    private const string Partly = "Only a part of the request reached the owner. It was not approved. Ask again in a shorter form, or later.";

    /// <summary>What sets the permissions or the rules of an agent, here or in its CLI: whoever writes there may do more from then on.</summary>
    [GeneratedRegex(@"(?<![\w.-])(?:agent\.json|granted\.json|\.(?:claude|codex|gemini|grok|qwen)[\\/]+(?:settings[\w.-]*\.json|config\.toml|hooks(?:\.json|[\\/]+[^\s""'`]*)?|(?:rules|agents|commands|skills)(?:[\\/]+[^\s""'`]*)?)|\.agents[\\/]+skills(?:[\\/]+[^\s""'`]*)?|\.claude\.json|\.(?:git[\\/]+hooks|husky)(?:[\\/]+[^\s""'`]*)?|hooks\.json|[\w.-]*mcp[\w.-]*\.json|opencode\.jsonc?|(?:CLAUDE|AGENTS|GEMINI|QWEN)(?:\.\w+)*\.md)(?![\w-])", RegexOptions.IgnoreCase)] private static partial Regex Rules();
    [GeneratedRegex(@"^(?:Write|Edit|MultiEdit|NotebookEdit)\n|Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) ")] private static partial Regex Edits();
    /// <summary>How the text begins when it is about a file. A command does not begin like this, whatever is written in it.</summary>
    [GeneratedRegex(@"^(?:(?:Write|Edit|MultiEdit|NotebookEdit)|(?:Create|Overwrite|Edit|Write)(?: \w+)? (?:file|notebook))\n")] private static partial Regex AFile();
    [GeneratedRegex(@"^(?:Read|Grep|Glob|LS|NotebookRead)\n")] private static partial Regex Reads();

    [GeneratedRegex(@"^(?:file_path|notebook_path): .*$|Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) .*$", RegexOptions.Multiline)] private static partial Regex Named();

    /// <summary>A change in a file that gives power is said out loud. Null when it is about none of them.</summary>
    internal static string? Careful(string what)
    {
        what = what.ReplaceLineEndings("\n").Replace(Secrets.Broken.ToString(), "");
        if (Reads().IsMatch(what)) return null;
        // Of a change in a file, what counts is which file: the first lines of the screen have its path. What is written in it may only talk about another.
        if (AFile().IsMatch(what)) what = $"Write\n{string.Join('\n', what.Split('\n').Take(3).Concat(Named().Matches(what).Select(m => m.Value)))}";
        var all = Rules().Matches(what).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count == 0) return null;
        // All of them would not leave room for what is asked: two, and how many more.
        var files = string.Join(", ", all.Take(2).Select(f => Agent.Short(Secrets.Hide(Clean(f)), 50))) + (all.Count > 2 ? Texts.T($" and {all.Count - 2} more", $" e mais {all.Count - 2}") : "");
        var (sets, define) = all.Count > 1 ? ("set", "definem") : ("sets", "define");
        return Edits().IsMatch(what) ? Texts.T($"⚠️ *Careful*: this changes {files}, which {sets} what an agent may do or the rules it follows.", $"⚠️ *Atenção*: isto muda {files}, que {define} o que um agente pode fazer ou as regras que ele segue.")
            : Texts.T($"⚠️ *Careful*: this mentions {files}, which {sets} what an agent may do or the rules it follows.", $"⚠️ *Atenção*: isto cita {files}, que {define} o que um agente pode fazer ou as regras que ele segue.");
    }

    [GeneratedRegex("`{3,}")] private static partial Regex Ticks();
    /// <summary>Three together would end the block where the text is, and what comes after them would look like words of Agent Tray.</summary>
    internal static string Apart(string text) => Ticks().Replace(text, m => string.Join<char>('·', m.Value));
    /// <summary>One at the edge would join the three of the block.</summary>
    internal static string Block(string part) => $"```{(part.StartsWith('`') ? " " : "")}{part}{(part.EndsWith('`') ? " " : "")}```";

    /// <summary>What is too long for messages goes whole in a file, and here only how it begins. Null when it did not go, or is not certain to be there.</summary>
    private async Task<string?> InFile(string id, string body, bool now)
    {
        if (SendFile is null || body.Length > Most) return null;
        var folder = Directory.CreateTempSubdirectory("agent-tray-request-");
        try
        {
            var file = Path.Combine(folder.FullName, $"{Texts.T("request", "pedido")}-{id}.txt");
            await File.WriteAllTextAsync(file, body, new UTF8Encoding(true));
            if (await SendFile($"{Texts.T("request", "pedido")} {id}", file, Texts.T("All of what is asked in the next message.", "Tudo o que é pedido na próxima mensagem."), now) != Handover.Sent) return null;
            return Agent.Short(body, 500) + Texts.T($"\n(this is the beginning: all of it, {body.Length} characters, is in the file above)", $"\n(este é o começo: tudo, {body.Length} caracteres, está no arquivo acima)");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { store.Log($"approval {id}: the file did not go out: {e.Message}"); return null; }
        finally { try { folder.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.Log($"approval {id}: {e.Message}"); } }
    }

    /// <summary>Shows it to the owner. Null when they may say yes to it from there; otherwise why not, for an agent.</summary>
    /// <param name="does">What it is about in the words of the tool, when they are known apart from the screen: for the explanation.</param>
    private async Task<string?> Tell(Approval a, string what, bool now, string? does = null, bool trust = false, string? folder = null)
    {
        var body = Apart(Secrets.Hide(Clean(what), out var hidden)).Trim();
        Keep(a, body);
        // What was hidden may be a command that only looks like a password, so there is no yes to it from here.
        if (hidden) a.CanAllow = false;
        // So is how far a yes goes, and one that does not fit in the message.
        if (a.Reach.Any(r => Clean(r).Length > 300 || Apart(Clean(r)).Length > 300)) a.Reach = [];
        if (a.Reach.Any(r => { Secrets.Hide(Clean(r), out var h); return h; })) a.Reach = [];
        Explain.Meaning Explained() => Explain.Permission(does ?? what, a.CanAllow, a.Reach, trust, a.Who == Signature, folder);
        // What is well explained goes without the words of the program: they come when they are asked for, and there is no yes to what could not be shown then.
        var fits = body.Length <= Longest || SendFile is not null && body.Length <= Most;
        var brief = Explained().Known && (a.OnScreen || a.CanAllow && fits);
        if (brief) (body, a.CanAllow) = ("", a.CanAllow && fits);
        else if (body.Length > Longest && a.CanAllow && await InFile(a.Id, body, now) is { } begins) body = begins;
        var tooLong = body.Length > Longest;
        if (tooLong) (body, a.CanAllow) = (Agent.Short(body, Part - 1), false);
        var held = false; // a part of it did not go out, or waits for its time
        var parts = brief ? [""] : Courier.Split(body, Part);
        if (parts.Count > 1) lock (_lock) _open[a.OnlyNo = NewName()] = a;
        var no = a.OnlyNo ?? a.Id;
        static string Project(string id) => $"{Texts.T("request", "pedido")} {id}";
        var head = Texts.T($"✋ *{a.Who}* needs your approval:", $"✋ *{a.Who}* precisa da sua aprovação:") + (a.From.Length > 0 ? Texts.T($"\nAsked by: {a.From}", $"\nQuem pediu: {a.From}") : "") + (Careful(what) is { } careful ? "\n" + careful : "");
        string Missing() => a.OnScreen ? Texts.T($"Not all of it went out, so from here it can only be denied: *deny {no}*. To approve, use the computer.", $"Nem tudo saiu, então daqui só dá para negar: *negar {no}*. Para aprovar, use o computador.")
            : Texts.T("It was refused without waiting for you: not all of it could be shown here. The agent was told. There is nothing to answer.", "Foi recusado sem esperar por você: nem tudo pôde aparecer aqui. O agente foi avisado. Não precisa responder.");
        string Say(int i) => $"{Texts.T("always", "sempre")}{(a.Reach.Count > 1 ? $" {i + 1}" : "")}";
        string Foot() => a.CanAllow ? Texts.T($"Quote this message with the number, or answer *approve {a.Id}* or *deny {a.Id}*.", $"Cite esta mensagem com o número, ou responda *aprovar {a.Id}* ou *negar {a.Id}*.")
            : !a.OnScreen ? held && !hidden ? Missing() : hidden ? Texts.T("It was refused without waiting for you: a part of it is hidden here, because it looks like a password or personal data. The agent was told and may ask in another way. There is nothing to answer.",
                    "Foi recusado sem esperar por você: uma parte está oculta aqui, porque parece senha ou dado pessoal. O agente foi avisado e pode pedir de outro jeito. Não precisa responder.")
                : Texts.T("It was refused without waiting for you: it is too long to be shown here in full. The agent was told. There is nothing to answer.", "Foi recusado sem esperar por você: é longo demais para aparecer inteiro aqui. O agente foi avisado. Não precisa responder.")
            : held ? Missing()
            : hidden ? Texts.T($"A part of it is hidden here, because it looks like a password or personal data, so from here it can only be denied: *deny {no}*. To approve, see it on the computer.",
                $"Uma parte está oculta aqui, porque parece senha ou dado pessoal, então daqui só dá para negar: *negar {no}*. Para aprovar, veja no computador.")
            : Texts.T($"It does not fit here in full, so from here it can only be denied: *deny {no}*. To approve, use the computer.", $"Não coube inteiro aqui, então daqui só dá para negar: *negar {no}*. Para aprovar, use o computador.");
        // One that was refused at once waits for nothing, and says so at the end.
        string More(int i) => $"({i + 1}/{parts.Count})" + (a.CanAllow || a.OnScreen ? Texts.T($" It goes on in the next message. To deny it now: *deny {no}*.", $" Continua na próxima mensagem. Para negar já: *negar {no}*.") : "");
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) lock (_lock) if (!_open.ContainsKey(a.Id)) return null; // denied already: nobody needs the rest
            var end = i == parts.Count - 1;
            // Nothing is explained of what nobody can answer anymore.
            if (end) lock (_lock) Number(a);
            var plain = end && (a.CanAllow || a.OnScreen) ? Explained() + "\n\n" : "";
            string Said() => $"{(i == 0 ? head + "\n" : "")}{(brief ? "" : Block(parts[i]) + "\n")}{plain}{(end ? Foot() : More(i))}{(brief ? Original(a.Id) : "")}";
            if (Said().Length > Room && plain.Length > 0) { await Aside($"*{a.Who}*\n{plain.Trim()}", now); plain = ""; }
            var text = Said();
            Handover how;
            // The text says it all: the buttons only write the same answer.
            List<(string, string)> buttons = !end ? [] : [.. a.CanAllow ? [(Texts.T("✅ Approve", "✅ Aprovar"), $"{Texts.T("approve", "aprovar")} {a.Id}")] : Array.Empty<(string, string)>(),
                .. a.CanAllow ? a.Reach.Take(3).Select((_, i) => ($"♾️ {Texts.T("Always", "Sempre")}{(a.Reach.Count > 1 ? $" {i + 1}" : "")}", $"{Say(i)} {a.Id}")) : [],
                .. a.CanAllow || a.OnScreen ? [(Texts.T("🚫 Deny", "🚫 Negar"), $"{Texts.T("deny", "negar")} {no}")] : Array.Empty<(string, string)>(), .. brief ? [Ask(a.Id)] : Array.Empty<(string, string)>()];
            try { how = await Touch(Project(end && a.CanAllow ? a.Id : no), text, now, buttons); }
            catch (Exception e) when (i > 0 && e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                store.Log($"approval {a.Id}: part {i + 1} of {parts.Count} did not go out: {e.Message}");
                lock (_lock) a.CanAllow = false;
                await Send(Project(no), null, $"{head}\n{Missing()}", now); // if not even this goes, the request ends here
                return hidden ? Private : Partly;
            }
            if (how == Handover.Sent || how == Handover.Later && parts.Count == 1) continue;
            var could = a.CanAllow;
            lock (_lock) a.CanAllow = false;
            if (how == Handover.Later)
            {
                held = true;
                if (i < parts.Count - 1 || !could) continue; // the last part says it
                try { await Send(Project(no), null, $"{head}\n{Missing()}", now); }
                catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { store.Log($"approval {a.Id}: {e.Message}"); }
                continue;
            }
            var why = Texts.T("What it asks is not shown here: it seems to have a password or personal data.", "O que ele pede não aparece aqui: parece ter senha ou dado pessoal.");
            var then = a.OnScreen ? Texts.T($"See it on the computer, or answer *deny {no}*.", $"Veja no computador, ou responda *negar {no}*.")
                : Texts.T("It was refused without waiting for you, and the agent was told. There is nothing to answer.", "Foi recusado sem esperar por você, e o agente foi avisado. Não precisa responder.");
            await Send(Project(no), null, $"{head}\n{why} {then}", now);
            return Private;
        }
        return hidden ? Private : tooLong ? TooLong : held ? Partly : null;
    }

    /// <summary>What one notice of the courier holds, with some to spare.</summary>
    private const int Room = 1400;

    /// <summary>The explanation in a message of its own, when it does not fit with the question. Without it the question still goes.</summary>
    private async Task Aside(string text, bool now)
    {
        // A name that answers nothing: who quotes it did not see the question yet.
        try { await Send(Texts.T("approvals", "aprovacoes"), null, text, now); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { store.Log($"an explanation did not go out: {e.Message}"); }
    }

    internal const string SaidNo = "The owner said no.", Late = "The owner did not answer in time. It was not approved.", Unreached = "The owner could not be reached. It was not approved.";

    /// <summary>Waits for the decision about something an agent asked for. Null: the owner said yes. Otherwise, what to tell the agent.</summary>
    internal async Task<string?> Ask(string who, string what, CancellationToken end, string from = "", TimeSpan? patience = null)
    {
        using var spoken = Texts.Spoken(Speaks());
        var decided = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Add(who, true, false, yes => Task.FromResult(decided.TrySetResult(yes) ? null : Gone), from);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(end);
        limit.CancelAfter(patience ?? Patience);
        try
        {
            // Nobody has this one on a screen: what cannot be shown in the conversation cannot be approved anywhere.
            if (await Tell(a, what, true) is { } why) return why;
            return await decided.Task.WaitAsync(limit.Token) ? null : SaidNo;
        }
        catch (OperationCanceledException) { return Late; }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            store.Log($"approval of {who}: {e.Message}");
            return Unreached;
        }
        finally { Remove(a); }
    }

    // ---------------------------------------------------------------- terminals

    private sealed class Stopped
    {
        public required LiveSession Session { get; init; }
        public required long At { get; init; }
        public DateTime Next { get; set; }
        /// <summary>The question the owner already heard about, or never will by message; empty for one that can only be seen there.</summary>
        public string? Told { get; set; }
        /// <summary>The courier will never send this one there, and why.</summary>
        public (string There, string Why)? Failed { get; set; }
        /// <summary>Since when the courier does not know that conversation.</summary>
        public DateTime? Unknown { get; set; }
        /// <summary>A screen that came after the one that was told, and since when.</summary>
        public (string? Print, DateTime At, DateTime Since) Moved { get; set; }
        public int Times { get; set; }
        public Approval? Open { get; set; }
        /// <summary>The conversation it was told in.</summary>
        public string There { get; set; } = "";
    }

    private readonly Dictionary<int, Stopped> _stopped = [];
    private readonly SemaphoreSlim _watching = new(1);
    /// <summary>A terminal waits for an approval that could not be asked for here. For whoever is at the computer.</summary>
    internal string? Problem { get; private set; }
    /// <summary>For how long the courier may not know a conversation before that is for good.</summary>
    internal TimeSpan UnknownFor { get; init; } = Courier.Starting;

    /// <summary>Called at each round with the terminals that are open.</summary>
    internal async Task Watch(IReadOnlyList<LiveSession> live)
    {
        if (!_watching.Wait(0)) return;
        try
        {
            // Some options have words of ours: what is pressed later is compared with what was read now.
            var talk = Speaks();
            using var spoken = Texts.Spoken(talk);
            var place = Where();
            var there = $"{place?.Account}/{place?.Conversation}";
            var waiting = place is null ? [] : live.Where(l => l.Status == "waiting").ToList();
            Before();
            foreach (var (pid, s) in _stopped.ToList())
                if (!waiting.Any(l => l.Pid == pid && l.Started == s.Session.Started && l.StatusAt == s.At)) { Remove(s.Open); _stopped.Remove(pid); }
            foreach (var l in waiting)
            {
                if (AsksSecret(l)) continue; // asked for in another way
                if (!_stopped.TryGetValue(l.Pid, out var s)) _stopped[l.Pid] = s = new() { Session = l, At = l.StatusAt, Next = DateTime.UtcNow + (Before().Any(t => t.Pid == l.Pid && t.Started == l.Started) ? TimeSpan.Zero : Grace) };
                if (DateTime.UtcNow < s.Next || s.Times >= 5) continue;
                if (s.Failed is { } failed && failed.There != there) (s.Told, s.Failed, s.Unknown) = (null, null, null); // the owner chose another conversation
                var screen = Screen(l);
                var q = l.Cli == "claude" ? ScreenQuestion.Read(screen) : null;
                var c = q is null ? ScreenChoice.Read(screen, l.Cli) : null;
                if (q is null && c is null && JustTyped(l, screen)) continue; // it may show what was typed
                PendingCall? behind = null;
                if (l.Cli == "claude" && q is null && c is null)
                {
                    // The form of a server shows only the beginning of what it would do. The record has all of it.
                    string? all = null;
                    if (Waiting(l) is [var only] && only.Tool.Split("__") is ["mcp", var server, ..] && screen.Contains($"MCP server “{server}” requests"))
                        try { (all, behind) = (Questions.Describe(only.Tool, only.Input), only); } catch (InvalidOperationException) { }
                    var form = ServerForm.Read(screen);
                    // Opening its list decides nothing, and shows what there is to choose.
                    if (form is { Closed: true, At: "field" } && s.Told is null && ScreenChoice.Keys(screen) is { } shut && await Task.Run(() => Choose(l, shut.Print, ScreenChoice.Opens))) form = ServerForm.Read(screen = Screen(l));
                    c = form?.Asked(all);
                    // One that is answered key by key is not told again by itself: something on it may move.
                    if (c is null && s.Told is null && (c = ScreenChoice.Keys(screen, known: all is not null)) is not null && all is not null) c = c with { Text = $"{c.Text}\n\n{all}" };
                    if (c is null) behind = null;
                }
                string? about = null;
                if (l.Cli != "claude")
                {
                    // A key that only shows more decides nothing.
                    if (c?.Expands is not null && s.Told is null && await Task.Run(() => Choose(l, c.Print, ScreenChoice.ShowMore))) c = ScreenChoice.Read(screen = Screen(l), l.Cli);
                    if (c is null)
                    {
                        // Between two screens there is nothing to show yet.
                        if (screen.Length > 0 && !l.Still && ScreenState.Read(l.Cli, screen) != "waiting") continue;
                        c = ScreenChoice.Keys(screen, l.Cli);
                        // Another screen came by itself, as the end of a sign in: it is told when it stays, and not each time that something on it moves.
                        if (s.Told is not null && c is not null && c.Print != s.Told && (s.Moved.Print != c.Print || DateTime.UtcNow - s.Moved.At < Grace / 2)
                            && (s.Moved.Print is null || DateTime.UtcNow - s.Moved.Since < Grace * 4)) // one that never stays
                        {
                            if (s.Moved.Print != c.Print) s.Moved = (c.Print, DateTime.UtcNow, s.Moved.Print is null ? DateTime.UtcNow : s.Moved.Since);
                            continue;
                        }
                    }
                    if (c is { Whole: false } && Pending.Whole(l.Cli, screen, Waiting(l)) is { } all) (c, about) = (c with { Text = all.Text, Whole = true }, all.Id);
                    if (c is { Trust: true }) c = c with { Text = $"{c.Text}\n\n{l.Folder}" }; // the screen may cut it
                }
                var seen = q?.Print ?? c?.Print;
                if (s.Told is not null && (seen is null || seen == s.Told)) continue;
                Remove(s.Open);
                (s.Open, s.Failed, s.There) = (null, null, there);
                s.Moved = default;
                var first = s is { Told: null, Times: 0 };
                s.Told = seen ?? ""; // before it goes: an answer may come while it does, and change this
                try
                {
                    if (c is not null)
                    {
                        if (Copying(l, c) is { } way) c = c with { Way = way };
                        var (at, print) = (s.At, c.Print);
                        var call = behind?.Id ?? about;
                        if (l.Cli == "claude" && c is { Whole: false } or { Kind: ChoiceKind.Ask } && Pending.Of(c, Waiting(l)) is { } full) (c, call) = (c with { Text = full.Text, Whole = true }, full.Id);
                        // What was shown from the record is still what waits.
                        bool Same() => Look(l) is { Status: "waiting" } now && now.StatusAt == at && (call is null || Waiting(l).Any(p => p.Id == call));
                        s.Open = List(NameOf(l), c, option => Task.Run(() =>
                        {
                            using var same = Texts.Spoken(talk);
                            if ((option == 0 ? Look(l) is { Status: "waiting" } now && now.StatusAt == at : Same()) && Choose(l, print, option))
                            {
                                // After a key it may still be there: then it is shown as it is now.
                                if (c.Kind == ChoiceKind.Keys || l.Cli != "claude") (s.Told, s.Times, s.Next) = (null, Math.Max(0, s.Times - 1), DateTime.UtcNow.AddSeconds(1));
                                return null;
                            }
                            (s.Told, s.Next) = (null, DateTime.UtcNow);
                            return Gone;
                        }), Deliver is null || c.Kind is ChoiceKind.Other or ChoiceKind.Keys || c.Esc is null || l is not { TrayId: not null, Remote: null } ? null : (m, words) => Task.Run(() =>
                        {
                            using var same = Texts.Spoken(talk);
                            if (!Same()) { (s.Told, s.Next) = (null, DateTime.UtcNow); return Gone; }
                            m.Text = $"[Agent Tray: the owner answered in words, from far, the {(c.Kind == ChoiceKind.Plan ? "plan" : "question")} that was on this screen, and that is why it was closed: {Deliveries.Quoted(Agent.Short(c.Text, 400))}. "
                                + $"{(c.Kind == ChoiceKind.Plan ? "The plan is not approved: change it as they say, and show it again" : "This is the answer: go on with it")}.] {words}";
                            // Kept on disk first, and not typed while the question is there. Leaving it gives the turn back, and then the words are typed.
                            try { Deliver(l, m); }
                            catch (Exception e)
                            {
                                store.Log($"an answer in words was not kept: {e.Message}");
                                (s.Told, s.Next) = (null, DateTime.UtcNow);
                                return Texts.T("Your answer could not be kept, and nothing was done. The question comes again: answer it then.", "Não deu para guardar a sua resposta, e nada foi feito. A pergunta chega de novo: responda nela.");
                            }
                            if (Choose(l, print, 0)) return null;
                            (s.Told, s.Next) = (null, DateTime.UtcNow);
                            return Texts.T("Your answer is kept, but the question could not be closed. It is typed as soon as the terminal is free. If the question comes again, answer it with 0.",
                                "A sua resposta está guardada, mas não deu para fechar a pergunta. Ela é digitada assim que o terminal ficar livre. Se a pergunta chegar de novo, responda 0.");
                        }));
                        var told = first ? Again(l, print, there, call is not null) : null;
                        if (told is not null) { Renamed(s.Open, told); if (c.Kind != ChoiceKind.Ask) Keep(s.Open, Whole(c)); } // the owner has it already
                        Settle(l);
                        if (told is null) await Tell(s.Open, c, l.Folder);
                    }
                    else if (q is null) await Unread(NameOf(l), screen);
                    else
                    {
                        var (at, print) = (s.At, q.Print);
                        var call = q.Whole ? null : Pending.Of(q, Waiting(l));
                        string? whole = null;
                        try { if (call is not null) whole = Questions.Describe(call.Tool, call.Input); } catch (InvalidOperationException) { call = null; }
                        s.Open = Add(NameOf(l), q.CanAllow || call is not null, true, yes => Task.Run(() =>
                        {
                            // The moment it stopped tells two equal questions apart.
                            if (Look(l) is { Status: "waiting" } now && now.StatusAt == at && (!yes || call is null || Waiting(l).Any(p => p.Id == call.Id)) && Press(l, print, yes)) return null;
                            (s.Told, s.Next) = (null, DateTime.UtcNow); // if it still waits, it asks again, with another name
                            return Gone;
                        }), reach: q.Always, always: which => Task.Run(() =>
                        {
                            if (Look(l) is { Status: "waiting" } now && now.StatusAt == at && (call is null || Waiting(l).Any(p => p.Id == call.Id)) && Always(l, print, which)) return null;
                            (s.Told, s.Next) = (null, DateTime.UtcNow);
                            return Gone;
                        }));
                        var same = call ?? Pending.Of(q, Waiting(l));
                        string? does = null;
                        try { if (same is not null) does = Questions.Describe(same.Tool, same.Input); } catch (InvalidOperationException) { }
                        var told = first ? Again(l, print, there, true) : null;
                        var shown = whole is null ? q.File is { } f && Secrets.IsFile(f) ? $"{Secrets.Hidden}\nDo you want to change {f}?" : q.Text : whole;
                        if (told is not null) Keep(Renamed(s.Open, told), Apart(Secrets.Hide(Clean(shown))).Trim());
                        Settle(l);
                        if (told is null) await Tell(s.Open, shown, Hurry, does, q.Trust, l.Folder);
                    }
                    s.Times++;
                    s.Unknown = null;
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
                {
                    Remove(s.Open);
                    store.Log($"approval of a terminal: {e.Message}");
                    s.Unknown = e is CourierUnknown ? s.Unknown ?? DateTime.UtcNow : null;
                    // The same question would have the same end every time. It waits at the computer.
                    if (e is CourierRefused || DateTime.UtcNow - s.Unknown >= UnknownFor) s.Failed = (there, e.Message);
                    else (s.Told, s.Next) = (null, DateTime.UtcNow.AddMinutes(1));
                }
            }
            Remember();
            using var here = Texts.Spoken(null); // this one is for the computer
            Problem = _stopped.Values.Where(s => s.Failed is not null).Select(s => Texts.T($"{NameOf(s.Session)} waits for your approval, and you could not be asked by message: {s.Failed!.Value.Why}",
                $"{NameOf(s.Session)} espera a sua aprovação, e não deu para pedir por mensagem: {s.Failed!.Value.Why}")).FirstOrDefault();
        }
        finally { _watching.Release(); }
    }

    private List<PendingCall> Waiting(LiveSession l)
    {
        try { return Calls(l); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { store.LogOnce("what a terminal waits for", e); return []; }
    }

    /// <summary>One that cannot be answered from here: at least what it shows.</summary>
    private async Task Unread(string who, string screen)
    {
        var head = Texts.T($"⏸️ *{who}* is stopped at a question that has to be answered on the computer.", $"⏸️ *{who}* está parado numa pergunta que precisa ser respondida no computador.");
        var project = Texts.T("approvals", "aprovacoes");
        var shown = Apart(Secrets.Hide(Clean(string.Join('\n', screen.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim(' ', '─', '╌', '▔').Length > 0).TakeLast(12))))).Trim();
        if (shown.Length == 0 || await Send(project, null, $"{head}\n{Block(Agent.Short(shown, Part - 1))}\n{Explain.Screen()}", false) == Handover.Refused) await Send(project, null, head, false);
    }

    private Approval List(string who, ScreenChoice c, Func<int, Task<string?>> pick, Func<QueuedMessage, string, Task<string?>>? words)
    {
        Secrets.Hide(Clean($"{c.Text}\n{string.Join('\n', c.Options.Select(o => $"{o.Label}\n{o.About}"))}"), out var hidden);
        var all = !hidden && c.Whole;
        var options = c.Options.Select((o, i) => (Number: i + 1, o)).Where(x => all && x.o is { Types: false, Hides: false }).ToDictionary(x => x.Number, x => (c.Kind is ChoiceKind.Ask or ChoiceKind.Keys ? null : Explain.Does(x.o, c.Trust)) ?? Agent.Short(Clean(x.o.Label), 80));
        if (c.Esc is { } esc) options[0] = "Esc: " + Clean(esc);
        if (c.Chosen is not null && options.Keys.Any(k => k > 30)) options.Clear();
        if (c.Kind == ChoiceKind.Keys) { foreach (var k in options.Keys.Where(k => k > 0).ToList()) options[k] = Texts.T("pressed ", "apertado: ") + options[k]; }
        lock (_lock)
        {
            var id = NewName();
            return _open[id] = new() { Id = id, Who = Agent.Short(Apart(Secrets.Hide(Clean(who))).ReplaceLineEndings(" "), 80), CanAllow = false, OnScreen = true, Give = _ => Task.FromResult<string?>(Gone), Pick = pick, Options = options, Several = c.Chosen is not null, Words = all ? words : null };
        }
    }

    /// <summary>Shows a question with its list to the owner. Only the last message has the name, as it has the options.</summary>
    private async Task Tell(Approval a, ScreenChoice c, string? folder = null)
    {
        string Hidden(string text) => Apart(Secrets.Hide(Clean(text)));
        var head = Texts.T($"❓ *{a.Who}* is stopped at a question:", $"❓ *{a.Who}* está parado numa pergunta:") + (Careful(c.Text) is { } careful ? "\n" + careful : "")
            + (c.Blind ? Texts.T("\n⚠️ The program does not show what would be written, not even on the computer. To say yes is to accept it without seeing it.", "\n⚠️ O programa não mostra o que seria escrito, nem no computador. Dizer sim é aceitar sem ver.") : "");
        void NoChoice() { lock (_lock) { a.Words = null; foreach (var k in a.Options.Keys.Where(k => k > 0).ToList()) a.Options.Remove(k); } }
        var list = string.Join('\n', c.Options.Select((o, i) => $"*{i + 1}*. {Hidden(o.Label)}{(o.About.Length > 0 ? ": " + Hidden(Agent.Short(o.About, 160)) : "")}{(o.Types && a.Words is not null ? Texts.T(" (write it)", " (escreva)") : o.Hides ? Texts.T(" (only on the computer: there may be more to it than what is shown here)", " (só no computador: pode ter mais do que aparece aqui)") : o.Lasts ? Texts.T(" ⚠️ _it may count for more than this time_", " ⚠️ _pode valer para mais do que esta vez_") : o.Types ? Texts.T(" (only on the computer)", " (só no computador)") : Done(o) is { } done ? $" → _{done}_" : "")}"))
            + (a.Options.TryGetValue(0, out var esc) ? $"\n*0*. {Hidden(esc)}" : "");
        string? Done(ChoiceOption o) => c.Kind is ChoiceKind.Ask or ChoiceKind.Keys ? null : Explain.Does(o, c.Trust);
        string Foot() => a.Several && a.Options.Keys.Any(k => k > 0) ? Texts.T($"More than one may be chosen: quote this message with all the numbers, or answer *{a.Id} 1 2*.", $"Pode escolher mais de uma: cite esta mensagem com todos os números, ou responda *{a.Id} 1 2*.")
                + (a.Words is null ? "" : Texts.T(" Or write your answer instead of the numbers.", " Ou escreva a sua resposta no lugar dos números."))
            : a.Options.Keys.Any(k => k > 0) ? Texts.T($"Quote this message with the number, or answer *{a.Id} 1*.", $"Cite esta mensagem com o número, ou responda *{a.Id} 1*.")
                + (a.Words is null ? "" : Texts.T(" Or write your answer instead of the number.", " Ou escreva a sua resposta no lugar do número."))
                + (c.Kind == ChoiceKind.Keys ? Texts.T(" Each number presses that key, and then the screen comes again.", " Cada número aperta aquela tecla, e depois a tela chega de novo.") : "")
            : a.Words is not null ? Texts.T($"Quote this message and write your answer, or begin it with *{a.Id}*.", $"Cite esta mensagem e escreva a sua resposta, ou comece com *{a.Id}*.")
            : (a.Options.Count > 0 ? Texts.T($"Not all of it can be shown here, so from here it can only be left: *{a.Id} 0*. ", $"Nem tudo pode aparecer aqui, então daqui só dá para sair dela: *{a.Id} 0*. ") : "") + Texts.T("To choose, use the computer.", "Para escolher, use o computador.");
        var said = Explain.Choice(c with { Whole = c.Whole && a.Options.Keys.Any(k => k > 0) }, a.Words is not null, a.Options.GetValueOrDefault(0), folder);
        // An option that does not fit its line is whole before the list.
        var asked = Hidden(c.Options.Any(o => o.About.Length > 160) ? $"{c.Text}\n\n{string.Join('\n', c.Options.Select((o, i) => $"{i + 1}. {o.Label}: {o.About}"))}" : c.Text).Trim();
        // What an agent asks is already in its own words.
        var brief = said.Known && c.Kind != ChoiceKind.Ask;
        if (c.Kind != ChoiceKind.Ask) Keep(a, Whole(c));
        if (brief)
        {
            if (asked.Length > Longest && (SendFile is null || asked.Length > Most)) NoChoice();
            // Of a plan, how it begins: that is what is asked.
            asked = c.Kind == ChoiceKind.Plan ? Agent.Short(asked, 600) : "";
        }
        else if (asked.Length > Longest)
        {
            if ((a.Options.Keys.Any(k => k > 0) || a.Words is not null ? await InFile(a.Id, asked, Hurry) : null) is { } begins) asked = begins;
            else NoChoice();
        }
        var parts = brief && asked.Length == 0 ? [] : Courier.Split(Agent.Short(asked, Longest) is { Length: > 0 } text ? text : "…", Part);
        var project = $"{Texts.T("request", "pedido")} {a.Id}";
        // Only the last message has the name that chooses: the ones before it have another.
        var before = project;
        if (brief) list = "";
        var plain = (brief ? said : said with { Options = c.Kind == ChoiceKind.Keys ? said.Options : null }) + "\n\n";
        if (head.Length + list.Length + plain.Length + Foot().Length > Room) { await Aside($"*{a.Who}*\n{plain.Trim()}", Hurry); plain = ""; }
        string Last() => $"{(list.Length > 0 ? list + "\n" : "")}{plain}{Foot()}{(brief ? Original(a.Id) : "")}";
        var together = parts.Count > 0 && parts[^1].Length + Last().Length + head.Length < 1350;
        if (parts.Count > 1 || parts.Count == 1 && !together)
        {
            lock (_lock) if (_open.ContainsKey(a.Id)) _open[a.OnlyNo = NewName()] = a;
            before = $"{Texts.T("request", "pedido")} {a.OnlyNo ?? a.Id}";
        }
        for (var i = 0; i <= parts.Count; i++)
        {
            var end = i == parts.Count;
            if (end && together) break;
            var body = end ? $"{head}\n{Last()}" : $"{(i == 0 ? head + "\n" : "")}{Block(parts[i])}{(i == parts.Count - 1 && together ? "\n" + Last() : "")}";
            var last = end || together && i == parts.Count - 1;
            List<(string, string)> buttons = !last ? [] : [.. a.Options.Keys.Order().Where(k => k > 0 && !a.Several).Take(7).Select(k => ($"{k}. {Agent.Short(Hidden(brief ? a.Options[k] : c.Options[k - 1].Label).ReplaceLineEndings(" "), 34)}", $"{a.Id} {k}")),
                .. esc is null ? Array.Empty<(string, string)>() : [($"0. {Agent.Short(Hidden(brief ? Texts.T("Leave it", "Sair") : esc).ReplaceLineEndings(" "), 34)}", $"{a.Id} 0")], .. brief ? [Ask(a.Id)] : Array.Empty<(string, string)>()];
            var how = await Touch(last ? project : before, body, Hurry, buttons);
            // What was not seen cannot be chosen there: a part that waits for its time may come after the list.
            if (how == Handover.Later && !end && !(together && i == parts.Count - 1)) NoChoice();
            if (how != Handover.Refused) continue;
            NoChoice();
            await Send(project, null, $"{head}\n{Texts.T("What it asks is not shown here: it seems to have a password or personal data. See it on the computer.", "O que ele pergunta não aparece aqui: parece ter senha ou dado pessoal. Veja no computador.")}", Hurry);
            return;
        }
    }

    // ---------------------------------------------------------------- answers

    private static string Gone => Texts.T("This request is no longer open: it was already answered, it changed or it took too long. Nothing was pressed.", "Esse pedido não está mais aberto: já foi respondido, mudou ou passou do prazo. Nada foi apertado.");

    private static string Plain(string text) => string.Concat(text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Replace("*", "").Trim(' ', '.', '!', '"', '\n');

    /// <summary>True when the message was about an approval, so that no agent gets it. The same message may come by two listeners.</summary>
    internal bool Take(Incoming m)
    {
        if (Where() is not { } w) return false;
        using var spoken = Texts.Spoken(Speaks());
        // In any other conversation the name has to be written, and only the owner counts.
        var here = m.Conversation == w.Conversation && m.Account == w.Account;
        if (!here && m.Authority != "owner") return false;
        var quoted = here && m.For == Signature && Quoted().Match(m.Project ?? "") is { Success: true } p ? p.Groups["id"].Value : null;
        var plain = Plain(m.Words);
        if (Early(m, plain, quoted, here, w)) return true;
        if (Shows(m, plain, quoted, here)) return true;
        if (Listed(m, plain, quoted, here)) return true;
        // It came by another listener, and its question may be closed since then.
        if (Together().IsMatch(plain)) lock (_lock) if (_seen.Contains(m.Message.Id)) return true;
        if (here && Alone(m, plain, w) is { } alone)
        {
            lock (_lock)
            {
                if (_seen.Contains(m.Message.Id)) return true;
                _seen.Enqueue(m.Message.Id);
                if (_seen.Count > 200) _seen.Dequeue();
            }
            _ = Task.Run(async () =>
            {
                try { if (await alone() is { Length: > 0 } said) await Back(m, true, said); }
                catch (Exception e) { store.Log($"approval: {e.Message}"); }
            });
            return true;
        }
        var forever = Forever().Match(plain);
        var said = forever.Success ? forever : Words().Match(plain);
        var (word, typed) = (said.Groups["word"].Value, said.Groups["id"].Value);
        var always = !forever.Success ? 0 : forever.Groups["which"].Success ? int.Parse(forever.Groups["which"].Value) : -1;
        bool? yes = forever.Success ? true : Yes.Contains(word) ? true : No.Contains(word) ? false : null;
        if (quoted is null && (typed.Length == 0 || yes is null)) return false;
        if (yes is null && m.Authority != "owner") return false;
        lock (_lock)
        {
            if (!here && !_used.Contains(typed)) return false;
            if (_seen.Contains(m.Message.Id)) return true;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        if (m.Authority is null) return true; // forwarded, or nobody knows who
        _ = Task.Run(async () =>
        {
            try { await Back(m, here, await Decide(m.Authority, yes, typed, quoted, here, always)); }
            catch (Exception e) { store.Log($"approval: {e.Message}"); }
        });
        return true;
    }

    private Task Back(Incoming m, bool here, string text) => here || Reply is null ? Send(Texts.T("approvals", "aprovacoes"), m.Message.Id, text, true) : Reply(m, text);

    [GeneratedRegex(@"^(?:(?:pedido|request)\s+)?(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])?\W*(?<rest>.*)$", RegexOptions.Singleline)] private static partial Regex Chosen();
    [GeneratedRegex(@"^\W*(?:(?:pedido|request)\s+)?[bcdfghjkmnpqrstvwxz]{3}[2-9]\b[\s:,.*-]*", RegexOptions.IgnoreCase)] private static partial Regex Called();

    [GeneratedRegex(@"^\d{1,2}(?:(?:\s*[,;+]\s*|\s+(?:e\s+|and\s+)?)\d{1,2})*$")] private static partial Regex Together();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();

    /// <summary>An answer to a question with a list. The number says which option, and the name or the quoted message says which question.</summary>
    private bool Listed(Incoming m, string plain, string? quoted, bool here)
    {
        var said = Chosen().Match(plain);
        var id = said.Groups["id"].Success ? said.Groups["id"].Value : quoted;
        if (id is null) return false;
        var number = int.TryParse(said.Groups["rest"].Value, out var n) && n is >= 0 and < 100 ? n : -1;
        var numbers = Together().IsMatch(said.Groups["rest"].Value) ? Digits().Matches(said.Groups["rest"].Value).Select(x => int.Parse(x.Value)).Distinct().ToList() : [];
        Approval? a;
        lock (_lock)
        {
            a = _open.GetValueOrDefault(id);
            if (a is null ? number < 0 || !_used.Contains(id) : a.Pick is null && (number < 0 || a.Options.Count == 0)) return false;
            if (_seen.Contains(m.Message.Id)) return true;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        if (m.Authority is null) return true;
        _ = Task.Run(async () =>
        {
            try { await Back(m, here, await Pick(m, a, id, number, numbers, said.Groups["id"].Success ? Called().Replace(m.Words, "").Trim() : m.Words.Trim(), here)); }
            catch (Exception e) { store.Log($"approval: {e.Message}"); }
        });
        return true;
    }

    private async Task<string> Pick(Incoming m, Approval? a, string id, int number, List<int> numbers, string words, bool here)
    {
        if (m.Authority != "owner") return Texts.T("Only the owner answers this. The question is still waiting.", "Só o dono responde isso. A pergunta continua esperando.");
        if (a is null) return Gone;
        if (id == a.OnlyNo && number != 0) return Texts.T("That was only a part of the question, so nothing was done. Read it to the end, and answer its last message.",
            "Essa era só uma parte da pergunta, então nada foi feito. Leia até o fim e responda à última mensagem dela.");
        if (a.Pick is null)
        {
            // The numbers of a permission are another way to write its words.
            int yeses;
            lock (_lock)
            {
                if (!a.Options.ContainsKey(number)) return NotOne(a);
                yeses = a.Options.Count - 1;
            }
            return await Decide(m.Authority, number <= yeses, a.Id, null, here, number > 1 && number <= yeses ? number - 1 : 0);
        }
        var who = here ? a.Who : a.Id; // in another conversation there may be other people
        // Only a yes or a no says nothing about a question with a list.
        if (number < 0 && !(a.Several && numbers.Count > 0) && words.Any(char.IsLetterOrDigit) && !Yes.Contains(Plain(words)) && !No.Contains(Plain(words)) && !words.All(c => char.IsAsciiDigit(c) || char.IsWhiteSpace(c)))
        {
            Func<QueuedMessage, string, Task<string?>>? say;
            lock (_lock) if ((say = a.Words) is not null && !Drop(a)) return Gone;
            if (say is not null)
            {
                m.Message.From = $"{m.Account}/{m.Conversation}";
                if (await say(m.Message, words) is { } not) return not;
                store.Log($"question {a.Id}: answered in words");
                return Texts.T($"✅ {who}: your answer was given to it.", $"✅ {who}: a sua resposta foi entregue.");
            }
        }
        string? option;
        if (a.Several && number != 0 && numbers.Count > 0)
        {
            lock (_lock)
            {
                if (numbers.Any(k => k == 0 || !a.Options.ContainsKey(k))) return Texts.T($"One of those is not an option, and nothing was done. The options are: {string.Join(", ", a.Options.Keys.Order())}.", $"Uma dessas não é opção, e nada foi feito. As opções são: {string.Join(", ", a.Options.Keys.Order())}.");
                if (!Drop(a)) return Gone;
            }
            if (await a.Pick!(ScreenChoice.Together(numbers)) is { } not) return not;
            store.Log($"question {a.Id}: options {string.Join(' ', numbers)}");
            return $"✅ {who}: {string.Join(", ", numbers.Select(k => here ? a.Options[k] : k.ToString()))}";
        }
        lock (_lock)
        {
            if (!a.Options.TryGetValue(number, out option))
                return NotOne(a);
            if (!Drop(a)) return Gone; // one answer, even if two arrive together
        }
        if (await a.Pick!(number) is { } why) return why;
        store.Log($"question {a.Id}: option {number}");
        return $"✅ {who}: {(here ? option : number)}";
    }

    private static string NotOne(Approval a) => Texts.T($"That is not one of the options, and nothing was done. Answer with one of these: {string.Join(", ", a.Options.Keys.Order().Select(k => $"*{a.Id} {k}*"))}.",
        $"Essa não é uma das opções, e nada foi feito. Responda com uma destas: {string.Join(", ", a.Options.Keys.Order().Select(k => $"*{a.Id} {k}*"))}.");

    /// <summary>Who signs the requests, so that an answer that quotes one is known.</summary>
    internal const string Signature = "Agent Tray";

    /// <param name="always">A yes that lasts: its number, -1 when none was said, and 0 for a plain one.</param>
    private async Task<string> Decide(string authority, bool? yes, string typed, string? quoted, bool here, int always = 0)
    {
        if (authority != "owner") return Texts.T("Only the owner approves or denies. The request is still waiting.", "Só o dono aprova ou nega. O pedido continua esperando.");
        var id = typed.Length > 0 ? typed : quoted!;
        Approval? a;
        lock (_lock)
        {
            a = _open.GetValueOrDefault(id);
            var about = quoted is null ? null : _open.GetValueOrDefault(quoted);
            // One in several messages has two names, and any of them may be quoted.
            if (yes is null || quoted is not null && quoted != id && (a is null || a != about)) return about?.OnlyNo is { } first && first == quoted
                ? Texts.T($"I did not understand, and nothing was done. Answer *deny {quoted}*, or read the request to the end: its last message says how to approve it.", $"Não entendi, e nada foi feito. Responda *negar {quoted}*, ou leia o pedido até o fim: a última mensagem dele diz como aprovar.")
                : Texts.T($"I did not understand, and nothing was done. Answer *approve {quoted}* or *deny {quoted}*.", $"Não entendi, e nada foi feito. Responda *aprovar {quoted}* ou *negar {quoted}*.");
            if (a is null) return Gone;
            if (yes == true && !a.CanAllow) return a.OnScreen
                ? Texts.T($"This one can only be approved on the computer, because it was not shown here in full. To deny: *deny {id}*.", $"Esse só pode ser aprovado no computador, porque não apareceu inteiro aqui. Para negar: *negar {id}*.")
                : Texts.T("This one cannot be approved, because it was not shown here in full. The agent is told.", "Esse não pode ser aprovado, porque não apareceu inteiro aqui. O agente é avisado.");
            if (yes == true && id == a.OnlyNo) return Texts.T($"That was only a part of the request, so nothing was done. Read it to the end: its last message has the name that approves it. To deny it now: *deny {id}*.",
                $"Essa era só uma parte do pedido, então nada foi feito. Leia até o fim: a última mensagem dele tem o nome que aprova. Para negar já: *negar {id}*.");
            if (always != 0 && (a.Always is null || a.Reach.Count == 0)) return Texts.T($"This one has no answer that lasts, so nothing was done. Answer *approve {id}* for this time, or *deny {id}*.", $"Esse pedido não tem um sim que vale para sempre, então nada foi feito. Responda *aprovar {id}* para esta vez, ou *negar {id}*.");
            if (always > a.Reach.Count || always < 0 && a.Reach.Count > 1) return Texts.T($"Which of them? Answer *always 1 {id}* to *always {a.Reach.Count} {id}*. Nothing was done.", $"Qual deles? Responda de *sempre 1 {id}* a *sempre {a.Reach.Count} {id}*. Nada foi feito.");
            Remove(a); // one answer, even if two arrive together
        }
        if (always != 0)
        {
            var which = Math.Max(always, 1);
            if (await a.Always!(which) is { } not) return not;
            store.Log($"approval {id}: always");
            return here ? Texts.T($"♾️ Always approved: {a.Who} ({id}): {a.Reach[which - 1]}", $"♾️ Aprovado para sempre: {a.Who} ({id}): {a.Reach[which - 1]}") : $"♾️ {id}";
        }
        if (await a.Give(yes.Value) is { } why) return why;
        store.Log($"approval {id}: {(yes.Value ? "yes" : "no")}");
        var who = here ? $"{a.Who} ({id})" : id;
        return yes.Value ? Texts.T($"✅ Approved: {who}", $"✅ Aprovado: {who}") : Texts.T($"🚫 Denied: {who}", $"🚫 Negado: {who}");
    }
}
