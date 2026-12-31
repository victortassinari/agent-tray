using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What an MCP server asks through Claude Code, as whether a message may go: a text, at most one thing to choose, and Accept or Decline. One with more to fill in,
/// or drawn in another way, is not read.
/// </summary>
/// <param name="Field">What there is to choose, or null. The screen may cut it.</param>
/// <param name="Value">What is chosen in it now.</param>
/// <param name="Options">What there is to choose from. Null while the list is closed, and for a yes or no.</param>
/// <param name="Cursor">The option with the cursor, or -1.</param>
/// <param name="At">Where the cursor is: field, accept or decline.</param>
internal sealed partial record ServerForm(string Server, string Text, string? Field, string? Value, List<string>? Options, int Cursor, string At)
{
    [GeneratedRegex(@"^MCP server “(.+)” requests your input$")] private static partial Regex Asks();
    [GeneratedRegex(@"^  ([❯ ]) Accept  ([❯ ]) Decline$")] private static partial Regex Buttons();
    [GeneratedRegex(@"^  ([❯ ]) (\S.*?)\*?:$")] private static partial Regex Named();
    [GeneratedRegex(@"^(❯ )?[◯◉●○] (\S.*)$")] private static partial Regex Choice();
    [GeneratedRegex(@"\(\+\d+ more|…")] private static partial Regex Cut();

    /// <summary>It is a list that is closed: what there is in it is only seen after it opens.</summary>
    internal bool Closed => List && Options is null;
    private bool List { get; init; }
    internal string Print => ScreenChoice.PrintOf(string.Join('\n', (Options ?? []).Prepend(Same)));
    /// <summary>The same for the same form, whatever is chosen in it.</summary>
    private string Same => ScreenChoice.Bare($"{Server}\n{Text}\n{Field}");

    internal static ServerForm? Read(string screen)
    {
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        lines = [.. lines[(lines.FindLastIndex(l => l.StartsWith("──────────")) + 1)..].Where(l => l.Length > 0)];
        var end = lines.FindLastIndex(l => Buttons().IsMatch(l));
        if (end < 1 || Asks().Match(lines[0].Trim()) is not { Success: true } asks || !string.Join(' ', lines[(end + 1)..].Select(l => l.Trim())).EndsWith("esc to cancel")) return null;
        var buttons = Buttons().Match(lines[end]);
        // What is chosen is far to the right of its name.
        static bool Far(string l) => l.Length > 20 && l.AsSpan(0, 20).Trim().Length == 0;
        var at = lines.FindLastIndex(end - 1, end - 1, l => !Far(l));
        string? field = null, value = null;
        List<string>? options = null;
        var (cursor, list, on) = (-1, false, "");
        if (at >= 0 && at < end - 1)
        {
            if (Named().Match(lines[at]) is not { Success: true } named) return null;
            field = named.Groups[2].Value;
            if (named.Groups[1].Value == "❯") on = "field";
            var its = lines[(at + 1)..end].Select(l => l.Trim()).Where(l => l != "This field is required").ToList();
            if (its is ["▾", .. var each] && each.Count > 0)
            {
                if (each.Any(l => !Choice().IsMatch(l))) return null;
                (options, cursor, list) = ([.. each.Select(l => Choice().Match(l).Groups[2].Value)], each.FindIndex(l => l.StartsWith('❯')), true);
                if (options.Distinct().Count() != options.Count) return null;
            }
            else if (its is [var one]) (value, list) = (one.TrimStart('▸', ' '), one.StartsWith('▸'));
            else return null;
        }
        else at = end;
        // With another thing to fill in, or the cursor on something that is not known, it is not this form.
        if (lines[1..at].Any(l => Far(l) || l.TrimStart().StartsWith('❯'))) return null;
        if (buttons.Groups[1].Value == "❯") on += "accept";
        if (buttons.Groups[2].Value == "❯") on += "decline";
        // With the cursor out of it, a list and a yes or no look the same.
        if (on is not ("field" or "accept" or "decline")) return null;
        return new(asks.Groups[1].Value, string.Join('\n', lines[..at].Select(l => Secrets.Unmarked(l.Trim()))), field, value, options, cursor, on) { List = list };
    }

    /// <summary>What the owner reads. Null while its list is closed, or when it is not known what there is to choose.</summary>
    /// <param name="behind">All of what it would do, when the form shows only the beginning.</param>
    internal ScreenChoice? Asked(string? behind)
    {
        if (Closed || Field is not null && Options is null && (At != "field" || Value is not ("not set" or "Yes" or "No"))) return null;
        var text = behind is null ? Text : $"{Text}\n\n{behind}";
        if (Field is not null) text += $"\n\n{Secrets.Unmarked(Field)}" + (Field.Contains('…') ? Texts.T(" (cut on the screen)", " (cortado na tela)") : "");
        var accept = Texts.T("Accept", "Aceitar");
        List<ChoiceOption> options = [.. Field is null ? [new(accept, "", false)] : Options is null ? [new ChoiceOption($"{accept}: {Texts.T("Yes", "Sim")}", "", false)] : Options.Select(o => new ChoiceOption($"{accept}: {o}", "", false).Marked()),
            new(Texts.T("Decline", "Recusar"), "", false)];
        return new(text, options, behind is not null || !Cut().IsMatch(Text), 0, "cancel", Print);
    }

    /// <summary>Chooses in the form with this print, looking at the screen before each key. The last option declines.</summary>
    internal static bool Answer(Func<string> screen, Action<string> key, string print, int option, int pause)
    {
        if (Read(screen()) is not { } first || first.Print != print || first.Asked("") is not { } asked || option < 1 || option > asked.Options.Count || asked.Options[option - 1].Lasts) return false;
        var declines = option == asked.Options.Count;
        var wanted = first.Field is null ? null : first.Options is { } o && !declines ? o[option - 1] : "Yes";
        for (var i = 0; i < 40; i++)
        {
            if (Read(screen()) is not { } now || now.Same != first.Same) return false;
            if (now.Options is not null && !declines && !now.Options.Contains(wanted!)) return false;
            var ready = declines ? now.At == "decline" : now.At == "accept" && now.Value == wanted;
            if (ready)
            {
                Thread.Sleep(pause);
                if (Read(screen()) is not { } still || (still.Same, still.At, still.Value) != (now.Same, now.At, now.Value)) continue; // the owner may be there
                key("Enter");
                for (var n = 0; n < 15; n++) { Thread.Sleep(pause); if (Read(screen())?.Same != first.Same) return true; }
                return false;
            }
            key(declines || now.Value is not null && now.Value == wanted ? "Down"
                : now.At != "field" ? "Up"
                : first.Options is null ? "Space"
                : now.Options is null ? "Right"
                : now.Options.IndexOf(wanted!) is var to && to == now.Cursor ? "Space" : to > now.Cursor ? "Down" : "Up");
            Thread.Sleep(pause);
        }
        return false;
    }
}
