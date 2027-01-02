using System.Text;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What opencode, Grok, Antigravity, Codex and Qwen Code ask on the screen: a permission, the trust in a folder, a question of the model, a way to sign in. Each one draws it in its
/// own way, and takes the answer with its own keys. Everything here was captured from the real programs.
/// </summary>
public sealed partial record ScreenChoice
{
    /// <summary>The key that chooses each option at once. Null: the cursor goes there, and then Enter.</summary>
    public List<string>? Keyboard { get; init; }
    /// <summary>More than one may be chosen: which ones are, now. The Print does not change with them.</summary>
    public List<int>? Chosen { get; init; }
    /// <summary>What ends a question where more than one may be chosen.</summary>
    internal string Confirms { get; init; } = "Enter";
    /// <summary>What leaves it, when that is not Esc.</summary>
    internal string LeavesWith { get; init; } = "Esc";
    /// <summary>A key that shows more of what was cut, and decides nothing.</summary>
    public string? Expands { get; init; }
    /// <summary>The keys go somewhere else until this one is pressed.</summary>
    internal string? Focus { get; init; }
    /// <summary>It is about a folder.</summary>
    public bool Trust { get; init; }
    /// <summary>The CLI itself does not show what would be written, neither here nor at the computer.</summary>
    public bool Blind { get; init; }
    /// <summary>The buttons of opencode, where nothing but the preview of the second one says which is marked.</summary>
    private bool Buttons { get; init; }
    internal bool Previews { get; init; }

    [GeneratedRegex(@"^[\s│┃]*(?:┃|│)\s?")] private static partial Regex Border();
    [GeneratedRegex(@"\s*[▀█▄]$")] private static partial Regex Bar();
    [GeneratedRegex(@"^\s*… |\.\.\.$|…$|\bto expand\b|\bmore rows?\b")] private static partial Regex CutShort();

    private static List<string> Lines(string screen) => [.. screen.Split('\n').Select(l => l.TrimEnd())];

    /// <summary>The last block with a bar on its left, without the bar, and what is below it. Null when the screen ends with something else.</summary>
    private static (List<string> Body, List<string> Below)? Barred(string screen)
    {
        var lines = Lines(screen);
        var end = lines.FindLastIndex(l => l.TrimStart().StartsWith('┃'));
        if (end < 0) return null;
        var top = end;
        while (top > 0 && lines[top - 1].TrimStart().StartsWith('┃')) top--;
        var below = lines[(end + 1)..].Where(l => l.Trim().Length > 0).ToList();
        return below.Count > 2 ? null : ([.. lines[top..(end + 1)].Select(l => l.TrimStart()[1..])], below);
    }

    private static string Said(IEnumerable<string> lines) => Blank().Replace(string.Join('\n', lines.Select(l => Secrets.Unmarked(l.Trim()))), "\n\n").Trim();

    private static ScreenChoice Made(string text, List<ChoiceOption> options, bool whole, int cursor, string? esc) =>
        new(text, options, whole, cursor, esc, PrintOf(string.Join('\n', options.Select(o => Bare(o.Label + o.About)).Prepend(Bare(text))) + (whole ? "" : "\ncut")));

    // ---------------------------------------------------------------- opencode

    [GeneratedRegex(@"^\s*(\d+)\. (?:\[(.)\] )?(\S.*)$")] private static partial Regex Numbered();
    private const int Short = 6; // as many lines as opencode shows before it cuts, and it does not say that it did

    private static ScreenChoice? OfOpenCode(string screen)
    {
        if (Barred(screen) is not var (body, below) || below.Count > 0) return null;
        var foot = body.FindLastIndex(l => l.Trim().Length > 0);
        if (foot < 2) return null;
        if (body.FindIndex(l => l.Trim() == "△ Permission required") is var asked and >= 0 && body[foot].Contains("enter confirm"))
        {
            var at = body.FindLastIndex(foot - 1, l => l.Trim().Length > 0);
            var buttons = at <= asked ? [] : body[at].Split("   ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (buttons.Length < 2 || buttons[0] != "Allow once" || buttons[^1] != "Reject") return null;
            var last = body.FindLastIndex(at - 1, at - asked, l => l.Trim().Length > 0);
            var shown = body[(asked + 1)..(last + 1)];
            var previews = shown.Any(l => l.Contains("This will always allow"));
            // It cuts by rows, also the empty ones, and a command may have many: more than one together may be where it was cut. Made large it is the same, only later.
            var gap = Enumerable.Range(0, Math.Max(0, shown.Count - 1)).Any(i => shown[i].Trim().Length == 0 && shown[i + 1].Trim().Length == 0);
            var whole = !shown.Any(l => Bar().IsMatch(l) || CutShort().IsMatch(l)) && !gap && !body[foot].Contains("minimize")
                && shown.SkipWhile(l => l.Trim().Length == 0).Count() < Short && at - last <= 3;
            var made = Made(Said(shown.Select(l => Bar().Replace(l, ""))), [.. buttons.Select(b => new ChoiceOption(b, "", false))], whole, 0, Texts.T("reject", "recusar")) with { Buttons = true, Previews = previews };
            if (buttons.Length != 3) return made with { Options = [.. made.Options.Select(o => o with { Hides = o.Label.Contains("lways") })] };
            // With the mark on the second one it says what that covers. Only then is it chosen: before, it is a step that decides nothing.
            return previews ? made with { Options = [made.Options[1] with { Lasts = true }, new(Texts.T("Back, without deciding", "Voltar, sem decidir"), "", false)] }
                : made with { Options = [made.Options[0], made.Options[1] with { About = Texts.T("first it shows what that covers, and asks again", "antes mostra o que isso cobre, e pergunta de novo") }, made.Options[2]] };
        }
        if (!body[foot].Contains("esc dismiss")) return null;
        var start = body.FindLastIndex(l => l.Trim() == "Questions");
        if (start < 0) return null;
        var all = body[(start + 1)..foot];
        var cut = all.Any(l => Bar().IsMatch(l));
        // The last list that begins: the question may have one of its own. What an option is goes further to the right.
        var left = all.Where(l => Numbered().IsMatch(l)).Select(Indent).DefaultIfEmpty(0).Min();
        bool Option(string l, int n) => Indent(l) == left && Numbered().Match(l) is { Success: true } m && m.Groups[1].Value == n.ToString();
        var first = all.FindLastIndex(l => Option(l, 1));
        if (first < 0) // what was answered, before it goes
            return body[foot].Contains("enter submit") ? Made(Said(all), [new(Texts.T("Send the answers", "Enviar as respostas"), "", false)], !cut, 0, "dismiss") with { Kind = ChoiceKind.Ask, Keyboard = ["Enter"] } : null;
        var (options, chosen) = (new List<ChoiceOption>(), new List<int>());
        var boxes = false;
        foreach (var l in all.Skip(first).Where(l => l.Trim().Length > 0))
            if (Option(l, options.Count + 1))
            {
                var m = Numbered().Match(l);
                if (m.Groups[2].Success) { boxes = true; if (m.Groups[2].Value != " ") chosen.Add(options.Count + 1); }
                options.Add(new(m.Groups[3].Value, "", m.Groups[3].Value == "Type your own answer"));
            }
            else options[^1] = options[^1] with { About = $"{options[^1].About} {l.Trim()}".Trim() };
        return Made(Said(all[..first]), options, !cut, 0, "dismiss") with { Kind = ChoiceKind.Ask, Keyboard = [.. options.Select((_, i) => (i + 1).ToString())], Chosen = boxes ? chosen : null, Confirms = "Tab" };
    }

    // ---------------------------------------------------------------- Grok

    [GeneratedRegex(@"^\s*(?:(\w)\s+)?(?:\(([●○])\)|\[(.)\]) (\S.*)$")] private static partial Regex Dotted();
    [GeneratedRegex(@"^(?:Yes|Yes, proceed|No, reject\b.*)$")] private static partial Regex GrokOnce();

    private static ScreenChoice? OfGrok(string screen)
    {
        if (TrustQuestion.ByKey(screen))
        {
            var lines = Lines(screen).Where(l => l.Trim().Length > 0).ToList();
            var at = lines.FindLastIndex(l => l.Contains("Do you trust"));
            var yes = lines.FindIndex(at, l => l.Contains("Yes, proceed"));
            return Made(Said(lines[at..yes]), [new("Yes, proceed", "", false), new("No, quit", "", false)], true, 0, null) with { Keyboard = ["y", "n"], Trust = true };
        }
        if (Barred(screen) is not var (body, below)) return null;
        var first = body.FindIndex(l => Dotted().IsMatch(l));
        if (first < 0 || below.Count == 0) return null;
        var footer = string.Join(' ', below);
        var question = footer.Contains("Shift+x:dismiss");
        if (!question && !footer.Contains(":select") && !footer.Contains("Tab:permission")) return null;
        var (options, keys, chosen, cursor, boxes) = (new List<ChoiceOption>(), new List<string>(), new List<int>(), 0, false);
        foreach (var l in body.Skip(first).TakeWhile(l => !l.TrimStart().StartsWith('[') || Dotted().IsMatch(l)).Where(l => l.Trim().Length > 0))
            if (Dotted().Match(l) is { Success: true } m)
            {
                if (m.Groups[3].Success) { boxes = true; if (m.Groups[3].Value != " ") chosen.Add(options.Count + 1); }
                if (m.Groups[2].Value == "●") cursor = options.Count;
                var label = m.Groups[4].Value;
                options.Add(question ? new(label, "", label.StartsWith("Type your answer")) : new(label, "", false) { Lasts = !GrokOnce().IsMatch(label), Hides = !m.Groups[1].Success });
                keys.Add(m.Groups[1].Value);
            }
            else options[^1] = options[^1] with { About = $"{options[^1].About} {l.Trim()}".Trim() };
        // A trailing point is where it broke the line of a command.
        var shown = body[..first].Where(l => !l.Contains("edit pattern")).Select(l => l.Trim() is ['│' or '┆', ..] and var c ? c[1..].Trim().TrimEnd('·') : l.Trim().TrimStart('›')).ToList();
        var whole = !shown.Any(l => CutShort().IsMatch(l));
        var made = Made(Said(shown), options, whole, cursor, question ? "dismiss" : Texts.T("reject", "recusar"));
        if (question) return made with { Kind = ChoiceKind.Ask, Keyboard = keys, Chosen = boxes ? chosen : null, LeavesWith = "X", Focus = footer.Contains("Tab:question") ? "Tab" : null };
        var no = options.FindIndex(o => o.Label.StartsWith("No, reject"));
        return no < 0 || keys[no].Length == 0 ? null : made with
        {
            Keyboard = keys, LeavesWith = keys[no], Focus = footer.Contains("Tab:permission") ? "Tab" : null, Blind = made.Text.StartsWith("Allow Edit") || made.Text.StartsWith("Allow Write"),
            Expands = !whole && $"{footer}{string.Join(' ', body)}".Contains("Ctrl+f", StringComparison.OrdinalIgnoreCase) ? "C-f" : null,
        };
    }

    // ---------------------------------------------------------------- lists with a cursor

    [GeneratedRegex(@"^(\s*)[›❯▶>] (?:\[(.)\] )?(?:(\d+)\. )?(?:\[(.)\] )?(\S.*)$")] private static partial Regex At();
    [GeneratedRegex(@"^(\s*)(?:\[(.)\] )?(?:(\d+)\. )?(?:\[(.)\] )?(\S.*)$")] private static partial Regex Off();
    [GeneratedRegex(@"(?:\b(?:navigate|navegar|choose)\b|\b(?:press )?enter\b.*\b(?:confirm|continue|select|submit|selecionar|confirmar)|\bselect ↑/↓)", RegexOptions.IgnoreCase)] private static partial Regex ListKeys();
    [GeneratedRegex(@"^(?:Write-in|Digite algo|Type something|Type your)", RegexOptions.IgnoreCase)] private static partial Regex OwnWords();
    /// <summary>To choose how to sign in, or how it looks: by the title, since a word may be anywhere, as in the name of a file.</summary>
    [GeneratedRegex(@"^\s*(?:(?:Choose|Select|Escolha|Selecione) [^?/\\\n]{0,50}\b(?:sign[ -]?in|log ?in|use Codex|colou?r scheme|theme|auth\w*)\b[^?/\\\n]*|Term(?:s|os) (?:of|de) [^?/\\\n]*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Title();
    [GeneratedRegex(@"\b(?:run|execute|edit|write|create|install|apply|delete|remove|overwrite|allow|trust|approve|send|push|permitir|executar|editar|aplicar|criar|apagar|instalar)\b[^\n]*\?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex ToDo();
    private static bool Safe(string text) => Title().IsMatch(text) && !ToDo().IsMatch(text);
    /// <summary>The first tool that is there is the one that asks: a command may have a line like it.</summary>
    private static bool AsksPerson(List<string> lines) => lines.Find(l => l.TrimStart().StartsWith("? ") && l.Length > 4) is { } title && title.TrimStart().StartsWith("? AskUserQuestion ");
    [GeneratedRegex(@"^(?:No|Cancel|Decline|Deny|Reject|Skip|Not now|Exit|Quit|Continue without|N[ãa]o|Cancelar|Recusar|Sair)\b", RegexOptions.IgnoreCase)] private static partial Regex Refuses();
    /// <summary>A list that is not known and is about doing something: there may be more of it than what is seen.</summary>
    [GeneratedRegex(@"\b(?:allow|permission|permitir|approve|aprovar|execute|executar|run|trust|overwrite|delete|aplicar)\b|^\s*\$ ", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Acts();

    /// <summary>A list with a cursor, where each option is a line, with a number or not, or a paragraph that begins with its name.</summary>
    private static ScreenChoice? OfList(string cli, string screen)
    {
        var lines = Lines(screen).Select(l => l.TrimStart() is ['│', ..] and var b ? b[1..].TrimEnd('│').TrimEnd() : l).ToList();
        var foot = lines.FindLastIndex(l => ListKeys().IsMatch(l));
        // Below it there is only what the CLI says of itself.
        if (foot < 0 && cli != "qwen" || foot >= 0 && lines[(foot + 1)..].Count(l => l.Trim().Length > 0) > 3) return null;
        var at = lines.FindLastIndex(foot < 0 ? lines.Count - 1 : foot, l => At().IsMatch(l));
        if (at < 0) return null;
        // Two columns: what is on the right is a sample.
        if (lines[at].Contains("   │")) return null;
        var mark = At().Match(lines[at]);
        var column = mark.Groups[1].Length + 2;
        var numbered = mark.Groups[3].Success;
        string Boxes(Match m) => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value;
        bool Boxed(Match m) => m.Groups[2].Success || m.Groups[4].Success;
        Match? One(int i) => i == at ? mark : lines[i].Length > 0 && Indent(lines[i]) == column && Off().Match(lines[i]) is { Success: true } m && m.Groups[3].Success == numbered && (numbered || Boxed(m) == Boxed(mark)) ? m : null; // the one to write in may have no box
        int Number(Match m) => int.Parse(m.Groups[3].Value);
        // With names and what they are in paragraphs, only the first line of each one is an option.
        var paragraphs = !numbered && at + 1 < lines.Count && One(at + 1) is not null && (at == 0 || lines[at - 1].Trim().Length == 0)
            && Enumerable.Range(1, foot < 0 ? lines.Count - 1 : foot - 1).Any(i => i != at && One(i) is not null && lines[i - 1].Trim().Length == 0);
        bool Starts(int i) => One(i) is not null && (!paragraphs || i == 0 || lines[i - 1].Trim().Length == 0);
        var starts = new List<int> { at };
        for (var i = at - 1; i >= 0 && (!numbered || Number(One(starts[0])!) > 1); i--)
        {
            if (Starts(i) && (!numbered || Number(One(i)!) == Number(One(starts[0])!) - 1)) starts.Insert(0, i);
            else if (lines[i].Trim().Length == 0 ? !paragraphs && !numbered : Indent(lines[i]) < column || !paragraphs && !numbered) break;
        }
        var last = at;
        var until = foot < 0 ? lines.Count : foot;
        for (var i = at + 1; i < until; i++)
        {
            if (Starts(i) && (!numbered || Number(One(i)!) == Number(One(starts[^1])!) + 1)) starts.Add(i);
            else if (lines[i].Trim().Length == 0) { if (paragraphs || numbered && i + 1 < until && One(i + 1) is not null) continue; break; }
            else if (Indent(lines[i]) < column || !numbered && !paragraphs && Indent(lines[i]) == column || lines[i].TrimStart().StartsWith("────")) break;
            last = i;
        }
        if (starts.Count < 2 || numbered && Number(One(starts[0])!) != 1) return null;
        var options = starts.Select((s, n) =>
        {
            var label = One(s)!.Groups[5].Value;
            return new ChoiceOption(label, string.Join(' ', lines[(s + 1)..(n + 1 < starts.Count ? starts[n + 1] : last + 1)].Select(l => l.Trim()).Where(l => l.Length > 0)), OwnWords().IsMatch(label));
        }).ToList();
        var top = lines.FindLastIndex(starts[0], l => l.TrimStart() is var r && (r.StartsWith("──────────") || r.StartsWith("----------")));
        var head = lines[(top + 1)..starts[0]].SkipWhile(l => l.Trim().Length == 0).ToList();
        var boxed = starts.Any(s => Boxed(One(s)!));
        var chosen = boxed ? starts.Select((s, n) => (n, On: Boxed(One(s)!) && Boxes(One(s)!) != " ")).Where(x => x.On).Select(x => x.n + 1).ToList() : null;
        var footer = foot < 0 ? "" : string.Join(' ', lines[foot..]);
        // What a command has in it is above the options. What is below them, and the options themselves, are only of the program.
        var permission = cli == "agy" && top >= 0 && footer.Contains("amend") && head.Count > 0 && head[0].Trim() == "Requesting permission for:";
        var once = !permission && lines[..starts[0]].Any(l => l.Trim() == "Requesting permission for:");
        var trust = !permission && !once && options.Count == 2 && options[0].Label is "Yes, I trust this folder" && options[1].Label.StartsWith("No") && head.Any(l => l.Trim().StartsWith("Do you trust the contents"));
        var asks = !permission && !once && (cli == "agy" && footer.Contains("esc skip") && head.Count > 0 && head[0].StartsWith("Question ")
            || cli == "qwen" && AsksPerson(lines) && (footer.Contains("↑/↓:") || options.Count == 2 && !options.Any(o => Acts().IsMatch(o.Label))));
        if (cli == "qwen" && asks) head = head[(head.FindLastIndex(l => l.Contains("? AskUserQuestion")) + 1)..].Where(l => !l.Contains("▸ ")).ToList(); // the line of the tabs changes with each answer
        var text = Said(head);
        // A command with the line of the dialog in it may hide how it begins.
        var whole = !head.Any(l => CutShort().IsMatch(l) || Cut().IsMatch(l)) && (!permission || lines[..starts[0]].Count(l => l.Trim() == "Requesting permission for:") == 1);
        var unknown = !trust && !asks && !permission && !(Safe(text) && !Acts().IsMatch(text));
        if (!asks && !trust) options = [.. options.Select(o => permission ? o with { Lasts = o.Label is not ("Yes, run command" or "Yes" or "Yes, allow" or "Yes, allow once" or "No, cancel" or "No") } : o.Marked() is var x && o.Label.StartsWith("Trust all") ? x with { Lasts = true } : x)];
        // There may be more to it than what is known here: from far it is only refused.
        if (unknown) options = [.. options.Select(o => Refuses().IsMatch(o.Label) ? o : o with { Lasts = true, Hides = true })];
        var esc = footer.Contains("esc", StringComparison.OrdinalIgnoreCase) && !trust ? asks ? Texts.T("leave it", "sair") : "cancel" : null;
        return Made(text, options, whole, starts.IndexOf(at), esc) with { Kind = asks ? ChoiceKind.Ask : ChoiceKind.Other, Chosen = chosen, Trust = trust };
    }

    // ---------------------------------------------------------------- answering

    /// <summary>In place of an option: shows more of what was cut.</summary>
    internal const int ShowMore = 99;
    /// <summary>Several options in one number, below zero.</summary>
    internal static int Together(IEnumerable<int> options) => -options.Aggregate(0, (all, o) => all | 1 << o - 1);

    /// <summary>The same rules as <see cref="Answer"/>: everything is read again after each key, and nothing is pressed on another question.</summary>
    private static bool AnswerOther(string cli, Func<string> screen, Action<string> key, string print, int option, int pause)
    {
        ScreenChoice? Same() => Read(screen(), cli) is { } q && q.Print == print ? q : null;
        bool Left() { for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (Same() is null) return true; } return false; }
        if (Same() is not { } q) return false;
        // Codex, Qwen Code and opencode have all of it in the record, and who asked knows if it was shown. The others have nothing but the screen.
        var cut = !q.Whole && cli is not ("codex" or "qwen" or "opencode");
        if (q.Focus is { } focus)
        {
            key(focus);
            Thread.Sleep(pause * 2);
            if (Same() is not { Focus: null } there) return false;
            q = there;
        }
        if (option == ShowMore) { if (q.Expands is not { } more) return false; key(more); return Left(); }
        if (option == 0) { if (q.Esc is null) return false; key(q.LeavesWith); return Left(); }
        if (option < 0)
        {
            if (q.Chosen is null || cut) return false;
            for (var i = 0; i < 3 * q.Options.Count; i++)
            {
                if (Same() is not { Chosen: { } now } s) return false;
                var wrong = Enumerable.Range(1, s.Options.Count).FirstOrDefault(n => now.Contains(n) != ((-option & 1 << n - 1) != 0));
                if (wrong == 0) { key(s.Confirms); return Left(); }
                if (s.Options[wrong - 1].Types) return false;
                if (s.Keyboard is { } direct) key(direct[wrong - 1]);
                else if (s.Cursor != wrong - 1) key(wrong - 1 > s.Cursor ? "Down" : "Up");
                else key("Space");
                Thread.Sleep(pause);
            }
            return false;
        }
        if (option > q.Options.Count || cut || q.Chosen is not null || q.Options[option - 1] is { Types: true } or { Hides: true }) return false;
        if (q.Buttons)
        {
            if (q.Previews) { key(option == 1 ? "Enter" : "Left"); return Left(); }
            if (option == q.Options.Count) { key(q.LeavesWith); return Left(); }
            if (option == 2)
            {
                for (var i = 0; i < 3; i++) { if (Same() is null) return false; key("Right"); Thread.Sleep(pause * 2); if (Read(screen(), cli) is { Previews: true }) return true; }
                return false;
            }
            // The second one changes what is shown, and so says where the mark is: the first is to its left.
            if (q.Options.Count == 3)
            {
                for (var i = 0; ; i++)
                {
                    if (Read(screen(), cli) is not { Buttons: true } b) return false;
                    if (b.Previews) break;
                    if (i == 3 || b.Print != print) return false;
                    key("Right");
                    Thread.Sleep(pause * 2);
                }
                key("Left");
                Thread.Sleep(pause * 2);
                if (Same() is null) return false;
            }
            key("Enter");
            return Left();
        }
        if (q.Keyboard is { } keys) { if (keys[option - 1].Length == 0) return false; key(keys[option - 1]); return Left(); }
        for (var i = 0; i < 30; i++)
        {
            if (Same() is not { } now) return false;
            if (now.Cursor != option - 1) { key(option - 1 > now.Cursor ? "Down" : "Up"); Thread.Sleep(pause); continue; }
            Thread.Sleep(pause);
            if (Same() is not { } still || still.Cursor != option - 1) continue;
            key("Enter");
            return Left();
        }
        return false;
    }
}
