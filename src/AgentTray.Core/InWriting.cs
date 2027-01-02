using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>A question that a terminal wrote to the owner.</summary>
public sealed class WrittenQuestion
{
    public string Id { get; set; } = "";
    public string Terminal { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset At { get; set; }
    /// <summary>An answer came. Another one still goes, when it says the name.</summary>
    public bool Answered { get; set; }
}

/// <summary>
/// Claude Code asks where the owner last spoke (<see cref="LastSpoke"/>). What it asks in writing without anybody waiting, `atray question` takes to the conversation
/// of the approvals, and what the owner answers there is typed in the terminal that asked, whenever it comes, also after a restart.
/// </summary>
internal sealed partial class InWriting(Store store)
{
    internal required Func<ApprovalConfig?> Where { get; init; }
    /// <summary>What signs it, and the text. It throws when it did not go out.</summary>
    internal required Func<string, string, Task<Handover>> Send { get; init; }
    /// <summary>A message for a terminal. On disk before this returns, or it throws.</summary>
    internal required Action<string, QueuedMessage> Deliver { get; init; }
    /// <summary>A name that no request has.</summary>
    internal required Func<string> Name { get; init; }
    /// <summary>The language that the owner speaks there, as in <see cref="Approvals.Speaks"/>.</summary>
    internal Func<bool?> Speaks { get; init; } = () => null;
    internal const int Longest = 3000;
    private const int Kept = 100;

    private readonly Lock _lock = new();
    private readonly string _file = store.PathOf("questions.json");
    private List<WrittenQuestion>? _all;
    private List<WrittenQuestion> All => _all ??= Store.Read(_file, FileJson.Default.ListWrittenQuestion);

    [GeneratedRegex(@"^(?:question|pergunta) (?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])$")] private static partial Regex Quoted();
    [GeneratedRegex(@"^\W*(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])\b", RegexOptions.IgnoreCase)] private static partial Regex Called();

    /// <summary>
    /// The page of the vault of Acervo where the owner decides. The link looks like a key and opens nothing by itself: it asks for the login of who has to decide, is used once and
    /// lives 10 minutes. The ticket that brings the password is another thing, and does not pass.
    /// </summary>
    [GeneratedRegex(@"(?<!\S)https://[a-z0-9.-]+(?::\d+)?/(?:[a-z]{2}/)?confirmar-cofre/[\w-]{8,64}(?=[.,;)]?(?:\s|$))", RegexOptions.ECMAScript)] private static partial Regex Confirmation();

    // ---------------------------------------------------------------- how Claude Code opens

    private const string Mark = "[Agent Tray] ", Off = "AskUserQuestion,EnterPlanMode";
    /// <summary>Only letters that go through every command line as they are.</summary>
    internal const string Rule = Mark + "The owner speaks to you at this screen or from far, and you ask where they last spoke. If the last message begins with [Agent Tray], nobody looks at this screen: do not use the box of questions nor plan mode. "
        + "Write the whole question as text in plain and short words, in the language that the owner writes in, Portuguese or English: what you need, the options with numbers, what happens with each one, the one you recommend and the risk, in your answer to that message. If the owner typed the last message here, use the box of questions as always, in those same words. "
        + "When nobody waits in either place, as in a work of a schedule, run this command - atray question YOUR TEXT - (or with a single hyphen "
        + "as the text, to read it from standard input). After a question in writing, end your turn and do not wait in a loop. The answer is typed here when it comes. Ask only what you cannot decide alone, and all at once. "
        + "Never ask for a password or a code in a conversation. If you have the tools of a password vault, as the one of Acervo, ask it for the confirmation link, send only that link to the owner in the same way, "
        + "and wait in the background with the command that saves to a file, never with one that prints the password.";

    /// <summary>
    /// What is added to the command line. The person may have words of their own for the system prompt, and settings of their own: those stay, and Claude Code takes
    /// only one of each.
    /// </summary>
    internal static List<string> Arguments(IReadOnlyList<string> args, string settings) =>
        [.. args.Any(a => a == "--settings" || a.StartsWith("--settings=")) ? Array.Empty<string>() : ["--settings=" + settings],
         .. args.Any(a => a.StartsWith("--append-system-prompt")) ? Array.Empty<string>() : ["--append-system-prompt=" + Rule]];

    /// <summary>Written here at each opening, so it is not an option that the person chose. The first is of an earlier version, that never opened the box.</summary>
    internal static bool Ours(string name, IReadOnlyList<string> values) => name == "--disallowedTools" && values is [Off] || name == "--settings" && values is [var f] && Path.GetFileName(f) == LastSpoke.FileName || name == "--append-system-prompt" && values is [var v] && v.StartsWith(Mark);

    // ---------------------------------------------------------------- the question

    internal async Task<string> Ask(string terminal, string name, string text)
    {
        using var spoken = Texts.Spoken(Speaks());
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Length == 0) throw new ArgumentException("The question is empty.");
        if (text.Length > Longest) throw new ArgumentException($"The question is too long: {text.Length} characters, and up to {Longest} fit.");
        if (Where() is null) throw new InvalidOperationException("No conversation was chosen for this. Write the question as the last thing you say, and end your turn. The owner chooses one with: atray settings approvals");
        if (Confirmation().Replace(text, "-") is var rest && Secrets.Hide(rest) != rest) throw new ArgumentException("The question has something that looks like a password or personal data. Write it without that.");
        string id;
        lock (_lock)
        {
            do id = Name(); while (All.Any(q => q.Id == id));
            var before = All;
            // On disk before it goes: an answer may come at once, or after a restart.
            _all = [.. before.TakeLast(Kept - 1), new() { Id = id, Terminal = terminal, Text = text, At = DateTimeOffset.Now }];
            try { Store.Write(_file, _all, FileJson.Default.ListWrittenQuestion); } catch { _all = before; throw; }
        }
        var parts = Courier.Split(text, 1100);
        var late = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var head = Texts.T($"❓ *{name}* asks", $"❓ *{name}* pergunta") + (parts.Count > 1 ? $" ({i + 1}/{parts.Count})" : "") + ":\n";
            var foot = i < parts.Count - 1 ? "" : Texts.T($"\n\nTo answer, quote this message, or begin with *{id}*.", $"\n\nPara responder, cite esta mensagem ou comece com *{id}*.");
            var how = await Send(Texts.T($"question {id}", $"pergunta {id}"), head + parts[i] + foot);
            if (how == Handover.Refused) throw new InvalidOperationException("The courier refused the question: it seems to have a password or personal data. Write it in another way.");
            late |= how == Handover.Later;
        }
        store.Log($"question {id} of terminal {terminal}");
        return late ? "ok, the courier has it and sends it when it can. End your turn: the answer is typed here when it comes." : "ok. End your turn: the answer is typed here when it comes.";
    }

    /// <summary>It was asked, and no answer came yet.</summary>
    internal bool Waits(string id) { lock (_lock) return All.Any(q => q.Id == id && !q.Answered); }

    /// <summary>True when the message answers one of these. It goes to the terminal as any message of a conversation: closed, it opens, and what it says goes back there.</summary>
    internal bool Take(Incoming m)
    {
        if (Where() is not { } w || m.Authority != "owner" || m.Command is not null) return false;
        // In any other conversation the name has to be written.
        var id = m.Conversation == w.Conversation && m.Account == w.Account && m.For == Approvals.Signature && Quoted().Match(m.Project ?? "") is { Success: true } q ? q.Groups["id"].Value : Called().Match(m.Words) is { Success: true } c ? c.Groups["id"].Value.ToLowerInvariant() : null;
        WrittenQuestion? asked;
        lock (_lock) asked = id is null ? null : All.LastOrDefault(x => x.Id == id);
        if (asked is null) return false;
        m.Message.From = $"{m.Account}/{m.Conversation}";
        m.Message.Text = $"[Agent Tray: this is the answer of the owner to what you asked with atray question ({asked.Id}): {Deliveries.Quoted(Agent.Short(asked.Text, 400))}.] {m.Message.Text}";
        Deliver(asked.Terminal, m.Message);
        lock (_lock)
        {
            if (asked.Answered) return true;
            asked.Answered = true;
            try { Store.Write(_file, All, FileJson.Default.ListWrittenQuestion); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.LogOnce("a question that was answered", e); }
        }
        return true;
    }
}
