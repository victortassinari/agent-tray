using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <param name="Types">It opens a box to write in, so choosing it does not end the question.</param>
public sealed partial record ChoiceOption(string Label, string About, bool Types)
{
    [GeneratedRegex(@"\b(don.t ask (?:me )?again|always|in the future|all future|for (this|the rest of the) session|from now on|switch to|auto mode|accept edits|bypass|sempre|n[ãa]o perguntar|siempre)\b", RegexOptions.IgnoreCase)] private static partial Regex Lasting();
    /// <summary>It also decides what was not asked yet. An answer from far is only for this time.</summary>
    public bool Lasts { get; init; }
    /// <summary>A long option goes on in the next line.</summary>
    internal ChoiceOption Marked() => this with { Lasts = Lasting().IsMatch($"{Label} {About}") };
    [GeneratedRegex(@"^(?:Yes, proceed|Yes, allow once|Yes, continue|Sim, permitir uma vez|No\b|N[ãa]o\b)", RegexOptions.IgnoreCase)] private static partial Regex Once();
    /// <summary>For a CLI that speaks many languages: only what is known to be for one time.</summary>
    internal ChoiceOption Known() => this with { Lasts = !Once().IsMatch(Label) || Lasting().IsMatch(Label) };
}

/// <summary>Of the first two, an answer in words is as good: leaving the question gives the turn back, and the words are typed then.
/// Keys: a screen that is not a list that is known, answered one key at a time.</summary>
public enum ChoiceKind { Other, Ask, Plan, Keys }

/// <summary>
/// Any other question of Claude Code with a list to choose from: whether to import files, to use a server, which of these, a plan. It is read as it is, and who
/// decides chooses by the number. A permission and the trust in a folder are a <see cref="ScreenQuestion"/>, where only the yes of this time counts.
/// </summary>
/// <param name="Whole">False when a part did not fit the screen: then it can only be left with Esc.</param>
/// <param name="Esc">What Esc does, in the words of the screen, or null.</param>
/// <param name="Print">The same for the same question, wherever the cursor is.</param>
public sealed partial record ScreenChoice(string Text, List<ChoiceOption> Options, bool Whole, int Cursor, string? Esc, string Print)
{
    public ChoiceKind Kind { get; init; }
    [GeneratedRegex(@"^(\s*)❯ (?:(\d+)\. )?(\S.*)$")] private static partial Regex Pointed();
    [GeneratedRegex(@"\besc to (\w[\w ]*)", RegexOptions.IgnoreCase)] private static partial Regex Leave();
    [GeneratedRegex(@"\bDo you want to \S|\btrust (this folder|the files in this folder)\?", RegexOptions.IgnoreCase)] private static partial Regex Permission();
    [GeneratedRegex(@"^\[.?\] ")] private static partial Regex Box();
    [GeneratedRegex(@"^(Type something|Tell Claude what|Chat about)", RegexOptions.IgnoreCase)] private static partial Regex Written();
    [GeneratedRegex(@"^\s*[↑↓] \d+ more")] private static partial Regex More();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Blank();

    private static bool Rule(string line, params ReadOnlySpan<char> of) => line.Length >= 20 && line.AsSpan().TrimStart(' ').IndexOfAnyExcept(of) < 0;
    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    [GeneratedRegex(@"\s{3,}[↑↓]$")] private static partial Regex Scrolls();
    /// <summary>The window may change its width while the owner reads: the same words in other lines are the same question.</summary>
    internal static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != Secrets.Broken));
    internal static string PrintOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    public static ScreenChoice? Read(string screen, string cli = "claude") => cli == "claude" ? OfClaude(screen) : OfOther(cli, screen);

    [GeneratedRegex(@"^(\s*)› (\d+)\. (\S.*)$")] private static partial Regex Marked();
    [GeneratedRegex(@"^\s+(\d+)\. (\S.*)$")] private static partial Regex Unmarked();
    [GeneratedRegex(@"^  (Would you like to|Do you want to|Do you trust|Allow) \S.*")] private static partial Regex CodexAsks();
    [GeneratedRegex(@"^  \? \S")] private static partial Regex QwenAsks();
    [GeneratedRegex(@"\[… .*lines?\]|\bview all\b|\blines? hidden\b|\bshow more lines\b|\bfullscreen\b", RegexOptions.IgnoreCase)] private static partial Regex Cut();

    /// <summary>
    /// The list of Codex, and the one of Qwen Code. The others are left alone: opencode does not say which button is marked, and cuts a command without saying it.
    /// </summary>
    private static ScreenChoice? OfOther(string cli, string screen)
    {
        if (cli is not ("codex" or "qwen") || ScreenState.Read(cli, screen) != "waiting") return null;
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        var at = lines.FindLastIndex(l => Marked().IsMatch(l));
        if (at < 0) return null;
        var column = Marked().Match(lines[at]).Groups[2].Index;
        (int Number, string Label)? One(int i) => i == at ? (int.Parse(Marked().Match(lines[i]).Groups[2].Value), Marked().Match(lines[i]).Groups[3].Value)
            : Unmarked().Match(lines[i]) is { Success: true } m && m.Groups[1].Index == column ? (int.Parse(m.Groups[1].Value), m.Groups[2].Value) : null;
        var starts = new List<int> { at };
        for (var i = at - 1; i >= 0 && One(starts[0])!.Value.Number > 1; i--)
        {
            if (One(i) is { } o && o.Number == One(starts[0])!.Value.Number - 1) starts.Insert(0, i);
            else if (lines[i].Length == 0 || Indent(lines[i]) <= column) return null;
        }
        if (One(starts[0])!.Value.Number != 1) return null;
        var last = at;
        for (var i = at + 1; i < lines.Count && lines[i].Length > 0; i++)
        {
            if (One(i) is { } o && o.Number == One(starts[^1])!.Value.Number + 1) starts.Add(i);
            else if (Indent(lines[i]) <= column) break;
            last = i;
        }
        if (starts.Count < 2) return null;
        var options = starts.Select((s, n) => new ChoiceOption(string.Join(' ', lines[s..(n + 1 < starts.Count ? starts[n + 1] : last + 1)].Select((l, i) => i == 0 ? One(s)!.Value.Label : l.Trim())), "", false).Known()).ToList();
        // The first one that looks like it: a command may have a line like that, and what comes before it would not be seen.
        var top = lines.FindIndex(l => (cli == "codex" ? CodexAsks() : QwenAsks()).IsMatch(l));
        if (top > starts[0]) top = -1;
        var body = lines[(top < 0 ? Math.Max(0, starts[0] - 20) : top)..starts[0]];
        // Only a command, or the trust in a folder, is known to be all there: a change in a file, or a tool of a server, may show only a part and not say it.
        var known = top >= 0 && (cli == "qwen" ? lines[top].StartsWith("  ? Shell ") : lines[top].StartsWith("  Do you trust") || lines[top].StartsWith("  Would you like to run") && body.Any(l => l.StartsWith("  $ ")));
        var whole = known && !lines[top..].Any(Cut().IsMatch);
        var width = lines.Max(l => l.Length);
        var text = new StringBuilder();
        foreach (var l in body) text.Append(Secrets.Unmarked(l.Trim())).Append(l.Length >= Math.Max(60, width - 2) ? Secrets.Broken : '\n');
        var asked = Blank().Replace(text.ToString(), "\n\n").Trim();
        return new(asked, options, whole, starts.IndexOf(at), "cancel", PrintOf(string.Join('\n', options.Select(o => o.Label).Prepend(asked)) + (whole ? "" : "\ncut")));
    }

    private static ScreenChoice? OfClaude(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        // The question is the last thing on the screen, and says how to leave it.
        var end = lines.FindLastIndex(l => l.Length > 0);
        if (end > 0 && !Leave().IsMatch(lines[end]) && lines[end].StartsWith('─')) end = lines.FindLastIndex(end - 1, l => l.Length > 0); // the name of the conversation
        if (end < 0 || Leave().Match(lines[end]) is not { Success: true } leave) return null;
        var top = lines.FindLastIndex(end, l => l.Length > 0 && l[0] != ' ' && Rule(l, '─', '▔'));
        var body = lines[(top + 1)..end];
        if (body.Any(Permission().IsMatch)) return null;
        // More than one answer, or more than one question, does not fit one number: it is answered in words.
        if (lines[end].Contains("to toggle", StringComparison.OrdinalIgnoreCase) || lines[end].Contains("to switch", StringComparison.OrdinalIgnoreCase))
        {
            var several = Blank().Replace(string.Join('\n', body.Select(l => Secrets.Unmarked(l.Replace('❯', ' ').Trim()))), "\n\n").Trim();
            return new(several, [], false, 0, leave.Groups[1].Value.Trim(), PrintOf(several)) { Kind = ChoiceKind.Ask };
        }
        var at = body.FindLastIndex(l => Pointed().IsMatch(l));
        if (at < 0 || body.Count(l => l.TrimStart().StartsWith('❯')) != 1) return null;

        var m = Pointed().Match(body[at]);
        var numbered = m.Groups[2].Success;
        var column = numbered ? m.Groups[2].Index : m.Groups[3].Index;
        string? Label(int i)
        {
            if (i == at) return m.Groups[3].Value;
            var l = body[i];
            if (l.Length == 0 || Indent(l) != column) return null;
            if (!numbered) return l.Trim();
            var dot = l.IndexOf(". ", StringComparison.Ordinal);
            return dot > column && l[column..dot].All(char.IsAsciiDigit) ? l[(dot + 2)..].Trim() : null;
        }
        int Number(int i) => int.Parse(numbered ? body[i].TrimStart(' ', '❯').Split('.')[0] : "0");
        // From the one with the cursor, up and down, while the lines belong to the same list.
        var starts = new List<int> { at };
        for (var i = at - 1; i >= 0 && (!numbered || Number(starts[0]) > 1); i--)
        {
            if (Label(i) is not null && (!numbered || Number(i) == Number(starts[0]) - 1)) starts.Insert(0, i);
            else if (body[i].Length == 0 ? !numbered : Indent(body[i]) <= column) break;
        }
        var last = at;
        for (var i = at + 1; i < body.Count; i++)
        {
            if (Label(i) is not null && (!numbered || Number(i) == Number(starts[^1]) + 1)) starts.Add(i);
            else if (body[i].Length == 0) { if (!numbered) break; continue; }
            else if (Indent(body[i]) <= column) break;
            last = i;
        }
        if (starts.Count < 2 || numbered && Number(starts[0]) != 1) return null;
        List<ChoiceOption> options = [];
        for (var n = 0; n < starts.Count; n++)
        {
            var label = Label(starts[n])!;
            if (Box().IsMatch(label)) return null;
            var about = body[(starts[n] + 1)..(n + 1 < starts.Count ? starts[n + 1] : last + 1)].Select(l => l.Trim()).Where(l => l.Length > 0);
            options.Add(new(label, string.Join(' ', about), Written().IsMatch(label)));
        }

        var whole = top >= 0 && !body.Any(l => More().IsMatch(l) || Scrolls().IsMatch(l));
        var width = top < 0 ? int.MaxValue : lines[top].Length;
        var text = new StringBuilder();
        // A line that goes to the edge goes on in the next one: a password cut in two would not be seen as one.
        foreach (var l in body[..starts[0]].Where(l => !Rule(l, '─', '╌', '▔'))) text.Append(Secrets.Unmarked((l.StartsWith(" │ ") ? l[3..] : l).Trim())).Append(l.Length >= width - 2 ? Secrets.Broken : '\n');
        var asked = Blank().Replace(text.ToString(), "\n\n").Trim();
        var print = string.Join('\n', options.Select(o => Bare(o.Label + o.About)).Prepend(Bare(asked))) + (whole ? "" : "\ncut");
        var kind = lines[end].Contains("to navigate", StringComparison.OrdinalIgnoreCase) ? ChoiceKind.Ask : body.Any(l => l.Trim() == "Would you like to proceed?") ? ChoiceKind.Plan : ChoiceKind.Other;
        // What an agent asks may say "always" about anything.
        return new(asked, kind == ChoiceKind.Ask ? options : [.. options.Select(o => o.Marked())], whole, starts.IndexOf(at), leave.Groups[1].Value.Trim(), PrintOf(print)) { Kind = kind };
    }

    [GeneratedRegex(@"\(\+\d+ more|[↑↓] \d+ more|…")] private static partial Regex Unseen();
    [GeneratedRegex(@"\bbypass|\blog ?in\b|\bsign in\b|\bpassword\b|\bAPI key\b|\bpaste\b", RegexOptions.IgnoreCase)] private static partial Regex Delicate();
    [GeneratedRegex(@"\bto (?:confirm|select|submit|continue|navigate|toggle|expand|cancel|exit)\b|\bPress \S+ to\b", RegexOptions.IgnoreCase)] private static partial Regex Keyed();

    /// <summary>What each option presses, from 1.</summary>
    private static readonly string[] Pressed = ["Enter", "Up", "Down", "Right", "Space"];
    internal const int Opens = 4;

    /// <summary>
    /// A question of Claude Code that is not a list that is known, as the form of a server: the owner sees the screen and says which key to press, and then sees it
    /// again. What confirms is only there when all of it is on the screen and it is marked where it is, and never for a permission, the trust in a folder or a sign in. Null when the screen does not
    /// say that it waits for a key. <paramref name="known"/>: what the screen cuts is shown from the record, so only the marked line has to be whole, and the list of the form. It is not for saying whether a terminal waits: <see cref="Read"/> is.
    /// </summary>
    public static ScreenChoice? Keys(string screen, string cli = "claude", bool known = false)
    {
        if (cli != "claude" || Read(screen) is not null || ScreenQuestion.Read(screen) is not null) return null;
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        var top = lines.FindLastIndex(l => l.StartsWith("──────────") || l.StartsWith("▔▔▔▔▔▔▔▔▔▔"));
        var body = lines[(top + 1)..].SkipWhile(l => l.Length == 0).ToList();
        if (!body.Any(Keyed().IsMatch)) return null;
        var text = Blank().Replace(string.Join('\n', body.Select(l => Secrets.Unmarked(l))), "\n\n").TrimEnd();
        var marked = body.Where(l => l.TrimStart().StartsWith('❯')).ToList();
        var seen = top >= 0 && !(known ? marked : body).Any(Unseen().IsMatch) && !body.Any(l => More().IsMatch(l));
        var confirms = seen && marked.Count == 1 && !body.Any(l => Permission().IsMatch(l) || Delicate().IsMatch(l)) && !body.Any(l => new ChoiceOption(l, "", false).Marked().Lasts);
        List<ChoiceOption> options = [new("Enter", "", !confirms), new("↑", "", false), new("↓", "", false), new("→", "", false), new(Texts.T("Space", "Espaço"), "", !confirms)];
        return new(text, options, true, 0, Texts.T("leave it", "sair"), PrintOf("keys\n" + text)) { Kind = ChoiceKind.Keys };
    }

    /// <summary>
    /// Chooses in the question with this print, and in no other: it is read again after each key, and the Enter only comes with the cursor on the option. The
    /// options count from 1; 0 leaves with Esc. True when the question went away.
    /// </summary>
    public static bool Answer(Func<string> screen, Action<bool> arrow, Action enter, Action escape, string print, int option, int pause = 200, string cli = "claude", Action<string>? key = null)
    {
        if (ServerForm.Read(screen()) is { } form && form.Print == print && option > 0) return key is not null && ServerForm.Answer(screen, key, print, option, pause);
        // Whether what was cut was shown is known by who asked.
        if (Keys(screen(), cli, true) is { } raw && raw.Print == print)
        {
            if (option < 0 || option > raw.Options.Count || option > 0 && (raw.Options[option - 1].Types || key is null)) return false;
            if (option == 0) escape(); else key!(Pressed[option - 1]);
            for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (Keys(screen(), cli)?.Print != print) return true; }
            return option > 0; // a key may change nothing, as the arrow at the end of a list
        }
        if (option == 0 && ServerForm.Read(screen())?.Print == print)
        {
            escape();
            for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (ServerForm.Read(screen())?.Print != print) return true; }
            return false;
        }
        ScreenChoice? Same() => Read(screen(), cli) is { } q && q.Print == print ? q : null;
        for (var i = 0; i < 30; i++)
        {
            if (Same() is not { } q || option < 0 || option > q.Options.Count) return false;
            if (option > 0 && q.Options[option - 1] is { Types: true } or { Lasts: true }) return false;
            var far = option == 0 ? 0 : option - 1 - q.Cursor;
            if (far != 0) { arrow(far > 0); Thread.Sleep(pause); continue; }
            Thread.Sleep(pause);
            if (Same() is not { } still || option > 0 && still.Cursor != option - 1) continue;
            if (option == 0) escape(); else enter();
            for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (Same() is null) return true; }
            return false;
        }
        return false;
    }
}
