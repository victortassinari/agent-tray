using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// The question Claude Code asks in a folder it does not know. For who turned this on, it is answered with yes, and only after reading on the
/// screen that the cursor is on that option: any other question stays for the person.
/// </summary>
public static partial class TrustQuestion
{
    [GeneratedRegex(@"\btrust (this folder|the files in this folder)\?", RegexOptions.IgnoreCase)] private static partial Regex Question();
    [GeneratedRegex(@"^(❯\s*)?(\d\.\s*)?Yes, (I trust this folder|proceed)$")] private static partial Regex Yes();

    /// <summary>How many lines below the cursor the yes is (negative: above), or null when the question is not on the screen.</summary>
    public static int? Distance(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.Trim()).ToList();
        var asked = lines.FindLastIndex(l => Question().IsMatch(l));
        if (asked < 0) return null;
        int yes = lines.FindIndex(asked, Yes().IsMatch), cursor = lines.FindIndex(asked, l => l.StartsWith('❯'));
        return yes < 0 || cursor < 0 || Math.Abs(yes - cursor) > 3 ? null : yes - cursor;
    }

    /// <summary>True when the yes was given.</summary>
    public static bool Answer(Func<string> screen, Action<bool> arrow, Action enter)
    {
        if (Distance(screen()) is not { } far) return false;
        for (var i = 0; i < Math.Abs(far); i++) { arrow(far > 0); Thread.Sleep(200); }
        Thread.Sleep(300);
        if (Distance(screen()) != 0) return false;
        enter();
        return true;
    }
}
