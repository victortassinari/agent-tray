using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What a CLI is doing, read from the end of its screen, for the ones that do not write it down. "idle" needs the box where the person types and nothing
/// that says otherwise; what is not recognized is null, and nothing is typed there. The screens were captured from the real programs.
/// </summary>
public static partial class ScreenState
{
    /// <summary>One screen among several, in a line of its own.</summary>
    public static string Line(int pid, string? text) => $"{pid} {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text ?? ""))}\n";

    /// <summary>The screens in those lines. The last one may have been cut in the middle: without its end, it does not count.</summary>
    internal static Dictionary<int, string> Several(string lines)
    {
        var r = new Dictionary<int, string>();
        foreach (var line in lines.Split('\n')[..^1])
            if (line.TrimEnd('\r').Split(' ') is [var pid, var text] && int.TryParse(pid, out var n))
                try { r[n] = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text)); } catch (FormatException) { /* as if it was not read */ }
        return r;
    }

    [GeneratedRegex(@"^\s*[⠁-⣿]\s*\S")] private static partial Regex Spinner();
    [GeneratedRegex(@"^\s*› \d+\. ")] private static partial Regex Choice();
    [GeneratedRegex(@"^\s*(>|❯|›) \d+\. ")] private static partial Regex AnyChoice();
    [GeneratedRegex(@"\b(enter|esc|y|q)\b[^·|]*\bto (confirm|cancel|continue|submit|go back|close|select)\b|enter confirm", RegexOptions.IgnoreCase)] private static partial Regex Asks();
    [GeneratedRegex(@"\besc (again )?(to )?interrupt\b", RegexOptions.IgnoreCase)] private static partial Regex Interrupt();
    [GeneratedRegex(@"^\s*[─━]{10,}")] private static partial Regex Rule();
    [GeneratedRegex(@"^\s*(❯ )?\[[ ✓x]\] \d+\. ")] private static partial Regex Boxes();
    [GeneratedRegex(@"^\s*┃.*\([○●]\) ")] private static partial Regex Radio();
    [GeneratedRegex(@"^\s*│ ❯.*│$")] private static partial Regex GrokBox();
    [GeneratedRegex(@"trust the (contents|files)", RegexOptions.IgnoreCase)] private static partial Regex Trust();

    /// <summary>idle, working, waiting, or null.</summary>
    public static string? Read(string cli, string screen)
    {
        var all = screen.Split('\n').Select(l => l.TrimEnd().TrimEnd('█').TrimEnd()).Where(l => l.Length > 0).ToList();
        var end = all.TakeLast(16).ToList();
        if (end.Count == 0) return null;
        bool Any(Regex r) => end.Any(r.IsMatch);
        if (Any(Trust()) && !(cli == "codex" && Any(Interrupt()))) return "waiting";
        return cli switch
        {
            "codex" => Any(Elsewhere()) || Any(Choice()) || end.TakeLast(3).Any(l => Asks().IsMatch(l)) ? "waiting" : Any(Interrupt()) ? "working" : Codex(end) ? "idle" : null,
            "opencode" => end.Any(l => l.Contains("Permission required")) || end.TakeLast(3).Any(l => l.TrimStart().StartsWith('┃') && l.Contains("esc dismiss")) || end.TakeLast(3).Any(l => Asks().IsMatch(l)) ? "waiting" : OpenCode(end),
            "grok" => Any(Radio()) || end.TakeLast(3).Any(l => l.Contains("Shift+x:dismiss") || l.Contains("Select ↑/↓")) ? "waiting" : end.Any(l => l.Contains("stop]") || l.Contains("Starting session")) ? "working" : Any(GrokBox()) ? "idle" : null,
            "qwen" => Any(AnyChoice()) || Any(Boxes()) ? "waiting" : Any(Spinner()) ? "working" : Boxed(end, '>') || Boxed(end, '*') ? "idle" : null,
            "agy" => Agy(end),
            _ => null,
        };
    }

    [GeneratedRegex(@"\b(?:enter|esc|press|select|choose|sign in|log ?in|continue|password|api key|code|y/n|navigate)\b|[↑↓]|^[\s│┃]*[›❯▶>] \S", RegexOptions.IgnoreCase)] private static partial Regex Cue();

    /// <summary>A screen that is not known but seems to wait for a person, as a sign in of a new version: it only counts when it stays the same for a while.</summary>
    public static bool MayWait(string cli, string screen) => cli != "claude" && Read(cli, screen) is null && screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(24).Any(Cue().IsMatch);

    /// <summary>
    /// Whether an Esc ends a turn there, and does nothing else. Claude Code says by other means that it works, so for it this only leaves out a question, where Esc
    /// would be an answer.
    /// </summary>
    public static bool AtWork(string cli, string screen) => screen.Trim().Length > 0
        && (cli == "claude" ? ScreenQuestion.Read(screen) is null && ScreenChoice.Read(screen) is null && !screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(8).Any(l => Leaves().IsMatch(l)) && !screen.Split('\n').Any(l => Trust().IsMatch(l)) : Read(cli, screen) == "working");

    /// <summary>
    /// Ends the turn with Esc. Claude Code gives back to its box what it had not begun to answer, and the next message would be typed after it and go together: that is
    /// cleared, with two more, only when the box was empty before and so nobody was writing there.
    /// </summary>
    public static bool Stop(string cli, Func<string> screen, Func<(int Column, string Above, string Line)?> caret, Action escape, int pause = 200)
    {
        bool? Clean() => caret() is var (column, above, line) ? Empty(cli, column, above, line) : null;
        if (!AtWork(cli, screen())) return false;
        var clean = Clean() == true;
        escape();
        if (cli != "claude" || !clean) return true;
        for (var i = 0; i < 15 && screen().Contains("esc to interrupt", StringComparison.OrdinalIgnoreCase); i++) Thread.Sleep(pause);
        Thread.Sleep(pause * 2);
        // What was given back stays as it is. What changes is someone who writes there now.
        var back = caret();
        Thread.Sleep(pause * 2);
        if (caret() != back) return true;
        // In an empty box two of them open a menu, so it is looked at before each one.
        for (var i = 0; i < 2 && AtWork(cli, screen()) && !screen().Contains("esc to interrupt", StringComparison.OrdinalIgnoreCase) && Clean() == false; i++) { escape(); Thread.Sleep(pause); }
        return true;
    }

    /// <summary>A question or a menu, known or not: there the Esc is for it.</summary>
    [GeneratedRegex(@"\besc to (?!interrupt\b)\w", RegexOptions.IgnoreCase)] private static partial Regex Leaves();

    /// <summary>Codex does not take a message here: each letter is a command.</summary>
    [GeneratedRegex(@"This conversation is open in another app\s+r to retry")] private static partial Regex Elsewhere();

    public static bool HeldElsewhere(string screen) => screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(8).Any(Elsewhere().IsMatch);
    [GeneratedRegex(@"\b\d+ background terminals? running\b")] private static partial Regex CodexBackground();
    [GeneratedRegex(@"^\s*[▾▸▴▹▿]\s*Tasks \d+")] private static partial Regex GrokTasks();
    [GeneratedRegex(@"\b\d+ shells?\b")] private static partial Regex Shells();

    /// <summary>A command goes on after the turn ended, and the CLI says so at the bottom of its screen.</summary>
    public static bool Background(string cli, string screen)
    {
        var end = screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(12).ToList();
        return cli switch
        {
            "codex" => end.Any(CodexBackground().IsMatch),
            "opencode" or "qwen" => end.TakeLast(3).Any(Shells().IsMatch),
            "grok" => end.Any(GrokTasks().IsMatch),
            _ => false,
        };
    }

    /// <summary>
    /// Whether the box where the person types has nothing, by where the cursor is: a suggestion of the CLI looks like text, but leaves the cursor at the start.
    /// </summary>
    public static bool Empty(string cli, int column, string above, string line)
    {
        var mark = cli switch { "claude" or "grok" => '❯', "codex" => '›', "qwen" => '>', "opencode" => '┃', _ => '\0' };
        if (cli == "qwen" && line.TrimStart().StartsWith('*')) mark = '*'; // with full permission
        var at = line.IndexOf(mark);
        if (at < 0 || !line[..at].All(c => c is ' ' or '│')) return false;
        // Every line of the box of opencode starts the same way: the first one has an empty one above.
        return cli == "opencode" ? column == at + 3 && above.Trim() == "┃" : column == at + 2;
    }

    /// <summary>What was asked before starts with the same mark, so only the last one counts, with nothing but the footer below.</summary>
    private static bool Codex(List<string> end) => end.FindLastIndex(l => l.StartsWith("› ") || l == "›") is var i and >= 0 && end.Count - i <= 7 && end.Count - i > 1;

    private static string? OpenCode(List<string> end)
    {
        var i = end.FindLastIndex(l => l.TrimStart().StartsWith("╹▀"));
        if (i < 0 || i + 1 >= end.Count) return null;
        return end.Skip(i + 1).Any(l => Interrupt().IsMatch(l)) ? "working" : i > 0 && end[i - 1].TrimStart().StartsWith('┃') ? "idle" : null;
    }

    private static string? Agy(List<string> end)
    {
        // Above a question there may be what was asked before, between two rules, as if it was the box.
        if (end.TakeLast(3).Any(l => l.Contains("↑/↓ navigate"))) return "waiting";
        if (!Boxed(end, '>')) return end.TakeLast(3).Any(l => l.Contains("Navigate", StringComparison.OrdinalIgnoreCase) || Asks().IsMatch(l)) ? "waiting" : null;
        var footer = end[(end.FindLastIndex(Rule().IsMatch) + 1)..];
        return footer.Any(l => l.Contains("esc to cancel") || l.Contains("edit queued messages")) ? "working" : footer.Any(l => l.Contains("? for shortcuts")) ? "idle" : null;
    }

    /// <summary>The line where the person types, between two rules.</summary>
    private static bool Boxed(List<string> end, char mark)
    {
        var bottom = end.FindLastIndex(Rule().IsMatch);
        var top = bottom <= 0 ? -1 : end.FindLastIndex(bottom - 1, Rule().IsMatch);
        return top >= 0 && bottom > top + 1 && end[top + 1].TrimStart().StartsWith(mark);
    }
}
