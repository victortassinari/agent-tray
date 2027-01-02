using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// A yes or no question of Claude Code, read from the screen: a permission, or the trust in a folder. Only the plain yes counts, the one that is
/// worth for this time. A question with other answers is not one of these, and stays for the person at the computer.
/// </summary>
/// <param name="Text">What to show to who decides.</param>
/// <param name="CanAllow">False when part of it did not fit the screen: nobody says yes to what they did not see.</param>
/// <param name="Print">The same for the same question, wherever the cursor is.</param>
public sealed partial record ScreenQuestion(string Text, bool CanAllow, int Cursor, int Yes, int No, string Print)
{
    /// <summary>All of it is on the screen.</summary>
    public bool Whole { get; init; } = true;
    public bool Trust { get; init; }
    /// <summary>The other ones that say yes, and for how long or for what: whole, in the words of the screen.</summary>
    public List<string> Always { get; init; } = [];
    private List<int> AlwaysAt { get; init; } = [];
    /// <summary>The name of the file, when it is about writing one.</summary>
    public string? File { get; init; }
    /// <summary>The lines before the question, as they are.</summary>
    public List<string> Seen { get; init; } = [];
    [GeneratedRegex(@"^ Do you want to \S")] private static partial Regex Permission();
    [GeneratedRegex(@"^ ?Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) (.+?)\??$")] private static partial Regex OfFile();
    [GeneratedRegex(@"^ *(Do you )?trust (this folder|the files in this folder)\?$", RegexOptions.IgnoreCase)] private static partial Regex OfTrust();
    [GeneratedRegex(@"^ *(❯)? *(?:(\d+)\. )?(\S.*)$")] private static partial Regex Option();
    [GeneratedRegex(@"^ *↑ \d+ more lines?$")] private static partial Regex More();

    [GeneratedRegex(@"^─{10,} \S.* ─+$")] private static partial Regex Named();

    private static bool Rule(string line, char c) => line.Length >= 20 && line.All(x => x == c);

    public static ScreenQuestion? Read(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        // The question is the last thing on the screen. Anywhere else it is only a text that looks like one.
        var end = lines.FindLastIndex(l => l.Length > 0);
        // A conversation with a name has it in a line of its own below the question.
        if (end > 0 && Named().IsMatch(lines[end])) end = lines.FindLastIndex(end - 1, l => l.Length > 0);
        if (end < 0 || !lines[end].Contains("esc to cancel", StringComparison.OrdinalIgnoreCase)) return null;
        // What it is about comes one space to the right, so it cannot draw this line.
        var top = lines.FindLastIndex(end, l => Rule(l, '─'));
        var body = lines[(top + 1)..end];
        var asked = body.FindLastIndex(l => Permission().IsMatch(l) || OfTrust().IsMatch(l));
        if (asked < 0) return null;
        var trust = OfTrust().IsMatch(body[asked]);

        var (options, cursors, cut) = (new List<string>(), new List<int>(), false);
        var question = body[asked].Trim();
        foreach (var line in body.Skip(asked + 1).Where(l => l.Length > 0))
        {
            if (More().IsMatch(line)) { cut = true; continue; }
            if (Option().Match(line) is not { Success: true } m) continue;
            var (text, number) = (m.Groups[3].Value, m.Groups[2].Value);
            if (trust ? text.StartsWith("Yes, ") || text.StartsWith("No, ") : number == (options.Count + 1).ToString())
            {
                if (m.Groups[1].Success) cursors.Add(options.Count);
                options.Add(text);
            }
            else if (m.Groups[1].Success) return null;
            else if (options.Count > 0) options[^1] += " " + text;
            else if (!trust) question += " " + text; // a long name breaks the line of the question
        }
        int Only(Func<string, bool> which) => options.Count(which) == 1 ? options.FindIndex(o => which(o)) : -1;
        var yes = Only(o => trust ? o is "Yes, I trust this folder" or "Yes, proceed" : o == "Yes");
        var no = Only(o => o == "No" || o.StartsWith("No, "));
        if (yes < 0 || no < 0 || cursors.Count != 1) return null;

        var file = trust ? null : OfFile().Match(question) is { Success: true } named ? named.Groups[1].Value : null;
        var whole = top >= 0 && !cut;
        var before = body[..asked];
        List<int> lasting = trust || options.Any(o => o.Contains('…')) ? [] : [.. Enumerable.Range(0, options.Count).Where(i => options[i].StartsWith("Yes, "))];
        var about = trust ? body[asked..].TakeWhile(l => !options.Contains(Bare(l))) : before.Where(l => !Rule(l, '╌'));
        var width = top < 0 ? int.MaxValue : lines[top].Length;
        // A command that breaks into lines has a border on the left, which is not part of it and would cut a password in two.
        var shown = new StringBuilder();
        foreach (var l in about.Append(trust ? "" : " " + question)) shown.Append(Secrets.Unmarked((l.StartsWith(" │ ") ? l[3..] : l).Trim())).Append(l.Length >= width - 2 && !Rule(l.Trim(), '╌') ? Secrets.Broken : '\n');
        var print = string.Join('\n', body[..asked].Append(question).Concat(options)) + (top < 0 || cut ? "\ncut" : "");
        return new(Blank().Replace(shown.ToString(), "\n\n").Trim(), whole, cursors[0], yes, no, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(print)))[..32])
            { Whole = whole, Trust = trust, File = file, Seen = before, AlwaysAt = lasting, Always = [.. lasting.Select(i => options[i])] };
    }

    private static string Bare(string line) => Option().Match(line) is { Success: true } m ? m.Groups[3].Value : line.Trim();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Blank();

    /// <summary>
    /// Gives the answer to the question with this print, and to no other: it is read again after each key, and the Enter only comes with the cursor on the
    /// answer. True when the question went away.
    /// </summary>
    public static bool Answer(Func<string> screen, Action<bool> arrow, Action enter, string print, bool yes, int pause = 200) => Answer(screen, arrow, enter, print, q => yes ? q.Yes : q.No, pause);

    /// <summary>The same for a yes that lasts, by its number in <see cref="Always"/>, from 1.</summary>
    public static bool AnswerAlways(Func<string> screen, Action<bool> arrow, Action enter, string print, int which, int pause = 200) =>
        Read(screen()) is { } q && which >= 1 && which <= q.AlwaysAt.Count && Answer(screen, arrow, enter, print, s => s.AlwaysAt[which - 1], pause);

    private static bool Answer(Func<string> screen, Action<bool> arrow, Action enter, string print, Func<ScreenQuestion, int> at, int pause)
    {
        ScreenQuestion? Same() => Read(screen()) is { } q && q.Print == print ? q : null;
        for (var i = 0; i < 12; i++)
        {
            if (Same() is not { } q) return false;
            var far = at(q) - q.Cursor;
            if (far != 0) { arrow(far > 0); Thread.Sleep(pause); continue; }
            Thread.Sleep(pause);
            if (Same() is not { } still || still.Cursor != at(still)) continue;
            enter();
            for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (Same() is null) return true; }
            return false;
        }
        return false;
    }
}
