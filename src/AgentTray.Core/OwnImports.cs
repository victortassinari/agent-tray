namespace AgentTray.Core;

/// <summary>
/// An agent opened a terminal inside its own folder, and Claude Code asks whether to import the rules of that agent, which are one folder above. That is not of
/// someone else, so nobody has to answer. Anything that is not certain stays for the owner: a file from another place, a folder that brings its own rules, or
/// one that is a repository or a link to another place.
/// </summary>
internal static class OwnImports
{
    private const string Asks = "Allow external CLAUDE.md file imports?", Allow = "Yes, allow external imports";

    /// <summary>The option that allows it, from 1, or null when it is not for Agent Tray to say.</summary>
    internal static int? Option(ScreenChoice? c, string own, string folder)
    {
        if (c is not { Whole: true, Kind: ChoiceKind.Other } || !Plain(own, folder)) return null;
        var lines = c.Text.Split('\n', Secrets.Broken).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        int from = lines.IndexOf("External imports:"), to = lines.FindIndex(l => l.StartsWith("Important: "));
        if (lines.FirstOrDefault() != Asks || from < 0 || to <= from + 1) return null;
        // One that does not fit has "…" in the middle: it could be of another place.
        if (!lines[(from + 1)..to].All(f => Path.IsPathFullyQualified(f) && Rules(own, f))) return null;
        var yes = c.Options.FindIndex(o => o is { Label: Allow, Types: false, Lasts: false });
        return yes < 0 ? null : yes + 1;
    }

    /// <summary>The folder of the agent itself, or one inside it that brings nothing of its own.</summary>
    internal static bool Home(string own, string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(own)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), Same) || Plain(own, folder);

    private static readonly StringComparison Same = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static bool Inside(string own, string path) => Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(own)) + Path.DirectorySeparatorChar, Same);

    /// <summary>The rules file of the agent itself, and not one that a link brings from another place.</summary>
    private static bool Rules(string own, string file) => new[] { "AGENTS.md", "CLAUDE.md" }.Any(n => Path.GetFullPath(file).Equals(Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(own)), n), Same))
        && new FileInfo(file) is { Exists: true, LinkTarget: null };

    /// <summary>From the folder of the terminal up to the one of the agent, there is nothing that could have asked for an import but the agent's own rules.</summary>
    internal static bool Plain(string own, string folder)
    {
        try
        {
            if (!Inside(own, folder)) return false;
            for (var at = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))); at is not null && Inside(own, at.FullName); at = at.Parent)
                if (!at.Exists || at.LinkTarget is not null || new[] { ".git", ".claude", "CLAUDE.md", "CLAUDE.local.md" }.Any(n => Path.Exists(Path.Combine(at.FullName, n)))) return false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
