using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <param name="Types">It opens a box to write in, so choosing it does not end the question.</param>
public sealed record ChoiceOption(string Label, string About, bool Types);

/// <summary>
/// Any other question of Claude Code with a list to choose from: whether to import files, to use a server, which of these, a plan. It is read as it is, and who
/// decides chooses by the number. A permission and the trust in a folder are a <see cref="ScreenQuestion"/>, where only the yes of this time counts.
/// </summary>
/// <param name="Whole">False when a part did not fit the screen: then it can only be left with Esc.</param>
/// <param name="Esc">What Esc does, in the words of the screen, or null.</param>
/// <param name="Print">The same for the same question, wherever the cursor is.</param>
public sealed partial record ScreenChoice(string Text, List<ChoiceOption> Options, bool Whole, int Cursor, string? Esc, string Print)
{
    [GeneratedRegex(@"^(\s*)❯ (?:(\d+)\. )?(\S.*)$")] private static partial Regex Pointed();
    [GeneratedRegex(@"\besc to (\w[\w ]*)", RegexOptions.IgnoreCase)] private static partial Regex Leave();
    [GeneratedRegex(@"\bDo you want to \S|\btrust (this folder|the files in this folder)\?", RegexOptions.IgnoreCase)] private static partial Regex Permission();
    [GeneratedRegex(@"^\[.?\] ")] private static partial Regex Box();
    [GeneratedRegex(@"^(Type something|Tell Claude what|Chat about)", RegexOptions.IgnoreCase)] private static partial Regex Written();
    [GeneratedRegex(@"^\s*[↑↓] \d+ more")] private static partial Regex More();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Blank();

    private static bool Rule(string line, params ReadOnlySpan<char> of) => line.Length >= 20 && line.AsSpan().TrimStart(' ').IndexOfAnyExcept(of) < 0;
    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    public static ScreenChoice? Read(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        // The question is the last thing on the screen, and says how to leave it.
        var end = lines.FindLastIndex(l => l.Length > 0);
        if (end > 0 && !Leave().IsMatch(lines[end]) && lines[end].StartsWith('─')) end = lines.FindLastIndex(end - 1, l => l.Length > 0); // the name of the conversation
        if (end < 0 || Leave().Match(lines[end]) is not { Success: true } leave) return null;
        // More than one answer, or more than one question, does not fit one number.
        if (lines[end].Contains("to toggle", StringComparison.OrdinalIgnoreCase) || lines[end].Contains("to switch", StringComparison.OrdinalIgnoreCase)) return null;
        var top = lines.FindLastIndex(end, l => l.Length > 0 && l[0] != ' ' && Rule(l, '─', '▔'));
        var body = lines[(top + 1)..end];
        if (body.Any(Permission().IsMatch)) return null;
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

        var whole = top >= 0 && !body.Any(More().IsMatch);
        var width = top < 0 ? int.MaxValue : lines[top].Length;
        var text = new StringBuilder();
        // A line that goes to the edge goes on in the next one: a password cut in two would not be seen as one.
        foreach (var l in body[..starts[0]].Where(l => !Rule(l, '─', '╌', '▔'))) text.Append(Secrets.Unmarked((l.StartsWith(" │ ") ? l[3..] : l).Trim())).Append(l.Length >= width - 2 ? Secrets.Broken : '\n');
        var asked = Blank().Replace(text.ToString(), "\n\n").Trim();
        var print = string.Join('\n', options.Select(o => $"{o.Label}\n{o.About}").Prepend(asked)) + (whole ? "" : "\ncut");
        return new(asked, options, whole, starts.IndexOf(at), leave.Groups[1].Value.Trim(), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(print)))[..32]);
    }

    /// <summary>
    /// Chooses in the question with this print, and in no other: it is read again after each key, and the Enter only comes with the cursor on the option. The
    /// options count from 1; 0 leaves with Esc. True when the question went away.
    /// </summary>
    public static bool Answer(Func<string> screen, Action<bool> arrow, Action enter, Action escape, string print, int option, int pause = 200)
    {
        ScreenChoice? Same() => Read(screen()) is { } q && q.Print == print ? q : null;
        for (var i = 0; i < 30; i++)
        {
            if (Same() is not { } q || option < 0 || option > q.Options.Count) return false;
            if (option > 0 && (!q.Whole || q.Options[option - 1].Types)) return false;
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
