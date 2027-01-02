using System.Text.RegularExpressions;

namespace AgentTray.Core;

public enum Slipped
{
    Sent,
    /// <summary>Nothing was typed: it is not at work, asks something, or has a draft of the person in its box.</summary>
    NotNow,
    /// <summary>It was typed and there was no Enter, because the box was not seen with it.</summary>
    Left,
}

/// <summary>
/// Types a message in a CLI that is in the middle of a turn: every one of them takes it, and reads it between two steps. A question may open at any moment,
/// and an Enter there would accept what nobody read, so the text goes in as a paste, which a question ignores, and the Enter only goes after the text is
/// seen in the box, right where the cursor is.
/// </summary>
internal static partial class MidTurn
{
    [GeneratedRegex(@"^\s*[─━]{10,}")] private static partial Regex Rule();
    [GeneratedRegex(@"^\s*(>|❯|›) \d+\. ")] private static partial Regex Choice();
    [GeneratedRegex(@"\besc to cancel\b|\benter to (confirm|select|submit|continue)\b", RegexOptions.IgnoreCase)] private static partial Regex Asks();
    [GeneratedRegex(@"^\s*#1 \[Agent Tray\]", RegexOptions.Multiline)] private static partial Regex OursFirst();

    internal static Slipped Say(string cli, string line, Func<string> screen, Func<(int Column, string Above, string Line)?> caret, Action<string> type, Action enter, Action<int>? wait = null)
    {
        wait ??= Thread.Sleep;
        // Grok keeps what it gets for the end of the turn, unless there is another Enter with the box empty. It says when that works, and not in every step.
        bool Push()
        {
            if (cli != "grok" || !CanPush(screen()) || !Free(cli, screen(), caret())) return false;
            enter();
            return true;
        }
        if (line.Length == 0) return Push() ? Slipped.Sent : Slipped.NotNow;
        if (!Free(cli, screen(), caret())) return Slipped.NotNow;
        // Grok shows the marks of a paste as text.
        type(cli == "grok" ? line : $"\u001b[200~{line}\u001b[201~");
        var seen = 0;
        for (var i = 0; i < 50 && seen < 2; i++)
        {
            wait(100);
            seen = !Asking(cli, screen()) && caret() is { } c && There(c) ? seen + 1 : 0;
        }
        if (seen < 2) return Slipped.Left;
        enter();
        // Qwen ignores an Enter that comes too soon after a paste. While the text is seen in the box, another one goes to it and to nothing else.
        for (int i = 0, more = 0; i < 30 && caret() is { } c && There(c); i++)
        {
            wait(100);
            if (i % 8 == 7 && more++ < 3 && !Asking(cli, screen()) && caret() is { } now && There(now)) enter();
        }
        if (caret() is { } last && There(last)) return Slipped.Left;
        for (var i = 0; cli == "grok" && i < 10; i++) { wait(100); if (Push()) break; }
        return Slipped.Sent;
    }

    /// <summary>What Agent Tray typed in Grok is the next in line, and an Enter sends it now.</summary>
    internal static bool CanPush(string screen) => screen.Contains("Enter:send now") && OursFirst().IsMatch(screen);

    /// <summary>It is at work, asks nothing, and its box is empty. Claude Code writes on the disk that it is at work, so that is known before this.</summary>
    internal static bool Free(string cli, string screen, (int Column, string Above, string Line)? caret)
    {
        if (caret is not var (column, above, line) || Choice().IsMatch(line) || Asking(cli, screen)) return false;
        return cli switch
        {
            "claude" => Rule().IsMatch(above) && ScreenState.Empty(cli, column, above, line),
            "agy" => Rule().IsMatch(above) && line.StartsWith('>') && column == 2 && ScreenState.Read(cli, screen) == "working",
            _ => ScreenState.Empty(cli, column, above, line) && ScreenState.Read(cli, screen) == "working",
        };
    }

    private static bool Asking(string cli, string screen)
    {
        if (cli is not ("claude" or "agy")) return ScreenState.Read(cli, screen) == "waiting";
        // Below the box there is only the footer; a question takes the place of the box, and is all there.
        var lines = screen.Split('\n').Where(l => l.Trim().Length > 0).ToList();
        // The footer of Antigravity says "esc to cancel" when it works too, and with a long text the box is taller than what is read of the others.
        if (cli == "agy") return lines.TakeLast(3).Any(l => l.Contains("Navigate", StringComparison.OrdinalIgnoreCase) || Choice().IsMatch(l)) || !lines.TakeLast(4).Any(Rule().IsMatch);
        return ScreenQuestion.Read(screen) is not null || lines[(lines.FindLastIndex(Rule().IsMatch) + 1)..].Any(l => Asks().IsMatch(l) || Choice().IsMatch(l));
    }

    /// <summary>The cursor is right after the text: its end, or what the CLI shows in place of a long one.</summary>
    private static bool There((int Column, string Above, string Line) c)
    {
        var text = new string((c.Above.TrimEnd() + c.Line).Where(x => !char.IsWhiteSpace(x) && x is not ('│' or '┃')).ToArray());
        return text.Contains("[end]") || text.Contains("[Pasted");
    }
}
