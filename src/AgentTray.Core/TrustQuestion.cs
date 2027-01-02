using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// The question that Claude Code, Antigravity and Grok ask in a folder they do not know. For who turned this on, it is answered with yes, and only after reading on the
/// screen that the cursor is on that option: any other question stays for the person.
/// </summary>
public static partial class TrustQuestion
{
    [GeneratedRegex(@"\btrust (this folder|the files in this folder)\?|^Do you trust the contents of this (project|directory)\?$", RegexOptions.IgnoreCase)] private static partial Regex Question();
    [GeneratedRegex(@"^([❯>]\s*)?(\d\.\s*)?Yes, (I trust this folder|proceed)$")] private static partial Regex Yes();
    [GeneratedRegex(@"^[❯>]\s*(\d\.\s*)?(Yes|No), ")] private static partial Regex Cursor();
    [GeneratedRegex(@"^Yes, proceed\s+y$")] private static partial Regex YesKey();
    [GeneratedRegex(@"^No, quit\s+n$")] private static partial Regex NoKey();

    /// <summary>How many lines below the cursor the yes is (negative: above), or null when the question is not on the screen.</summary>
    public static int? Distance(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.Trim()).ToList();
        var asked = lines.FindLastIndex(l => Question().IsMatch(l));
        if (asked < 0) return null;
        int yes = lines.FindIndex(asked, Yes().IsMatch), cursor = lines.FindIndex(asked, Cursor().IsMatch);
        return yes < 0 || cursor < 0 || Math.Abs(yes - cursor) > 3 ? null : yes - cursor;
    }

    /// <summary>Grok shows no cursor: it has a key for each answer, and asks nothing else with these two.</summary>
    public static bool ByKey(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var asked = lines.FindLastIndex(l => Question().IsMatch(l));
        var yes = asked < 0 ? -1 : lines.FindIndex(asked, YesKey().IsMatch);
        return yes > 0 && yes - asked <= 6 && yes + 1 < lines.Count && NoKey().IsMatch(lines[yes + 1]) && lines.Count - yes <= 4;
    }

    /// <summary>True when the yes was given.</summary>
    public static bool Answer(Func<string> screen, Action<bool> arrow, Action enter, Action y)
    {
        if (ByKey(screen()))
        {
            Thread.Sleep(300);
            if (!ByKey(screen())) return false;
            y();
            return true;
        }
        if (Distance(screen()) is not { } far) return false;
        for (var i = 0; i < Math.Abs(far); i++) { arrow(far > 0); Thread.Sleep(200); }
        Thread.Sleep(300);
        if (Distance(screen()) != 0) return false;
        enter();
        return true;
    }
}
