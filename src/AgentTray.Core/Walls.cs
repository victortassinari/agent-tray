namespace AgentTray.Core;

/// <summary>What one agent or terminal may do with another.</summary>
[Flags]
public enum Access
{
    None = 0,
    /// <summary>It is in the list.</summary>
    See = 1,
    /// <summary>To ask it for something, or send it a message.</summary>
    Talk = 2,
    /// <summary>What it is doing and what it did: its screen, answers, history, messages and numbers.</summary>
    Watch = 4,
    /// <summary>To stop, open, close or change it, and to schedule something for it.</summary>
    Meddle = 8,
    All = 15,
}

/// <summary>What the owner lets <see cref="From"/> do with <see cref="Of"/>. It only takes away: whatever permission already refused stays refused.</summary>
public sealed class Wall
{
    /// <summary>"group:name", "agent:id" or "terminal:id". "group:" is whatever has no group.</summary>
    public string Of { get; set; } = "";
    /// <summary>The same, or "others": whoever is not in the group of <see cref="Of"/>.</summary>
    public string From { get; set; } = Walls.Others;
    /// <summary>see, talk, watch and meddle. Empty: nothing, not even to see that it exists.</summary>
    public List<string> Allow { get; set; } = [];
}

/// <summary>The rules between groups, and their exceptions. Without one that fits, everything is as if there were none.</summary>
public static class Walls
{
    public const string Others = "others", Group = "group:", Agent = "agent:", Terminal = "terminal:";
    public static readonly string[] Words = ["see", "talk", "watch", "meddle"];

    public static Access Read(IEnumerable<string> words)
    {
        var a = Access.None;
        foreach (var w in words.Select(w => w.Trim().ToLowerInvariant()).Where(w => w.Length > 0))
            a |= Array.IndexOf(Words, w) is var i and >= 0 ? (Access)(1 << i) : throw new ArgumentException($"There is no {w} here. Use: {string.Join(", ", Words)}.");
        // Who talks to it, or sees what it does, knows that it is there.
        return a == Access.None ? a : a | Access.See;
    }

    public static List<string> Write(Access a) => [.. Words.Where((_, i) => a.HasFlag((Access)(1 << i)))];

    /// <summary>In their place and without repeated ones. The last one that was said for the same two counts.</summary>
    internal static List<Wall> Clean(IEnumerable<Wall> walls, IReadOnlyList<string> groups)
    {
        string Name(string who, bool from)
        {
            who = who.Trim();
            if (from && who.Equals(Others, StringComparison.OrdinalIgnoreCase)) return Others;
            if (who.StartsWith(Group)) return who == Group ? who : Group + (groups.FirstOrDefault(g => g.Equals(who[Group.Length..].Trim(), StringComparison.OrdinalIgnoreCase)) ?? "\n");
            return who.StartsWith(Agent) && who.Length > Agent.Length || who.StartsWith(Terminal) && who.Length > Terminal.Length ? who.ToLowerInvariant() : throw new ArgumentException($"This is not a group, an agent nor a terminal: {who}");
        }
        // A group that is gone takes its rules with it.
        return [.. walls.Select(w => new Wall { Of = Name(w.Of, false), From = Name(w.From, true), Allow = Write(Read(w.Allow)) }).Where(w => !w.Of.Contains('\n') && !w.From.Contains('\n') && w.Of != w.From | w.Of.StartsWith(Group)).Reverse().DistinctBy(w => (w.Of, w.From)).Reverse()];
    }

    /// <summary>The first that fits: what is said of the one itself, then of its group; and in each, for who asks, for their group and for the others.</summary>
    /// <param name="opened">Who asks opened it, so it is theirs unless the owner said something of that very one.</param>
    internal static Access Between(IReadOnlyList<Wall> walls, string who, string group, string target, string its, bool opened = false)
    {
        foreach (var of in new[] { target, Group + its })
        {
            if (of.Length == 0) continue;
            foreach (var from in new[] { who, Group + group, group != its ? Others : null })
                if (from is not null && walls.FirstOrDefault(w => w.Of == of && w.From == from) is { } it) return Read(it.Allow);
            if (opened) return Access.All;
        }
        return Access.All;
    }
}
