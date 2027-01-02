using System.Security.Cryptography;
using System.Text;

namespace AgentTray.Core;

/// <summary>The page that teaches the CLIs of this computer to use Agent Tray. It is put where they look for skills only when someone asks, and what a person changed in it is left alone.</summary>
public static class Skill
{
    private const string Marker = ".installed-by-agent-tray";

    public static string Text { get; } = Read();

    private static string Read()
    {
        using var r = new StreamReader(typeof(Skill).Assembly.GetManifestResourceStream("SKILL.md")!, Encoding.UTF8);
        return r.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>Claude Code has a folder of its own, and so does Antigravity; Codex, opencode, Grok and Qwen Code read the common one.</summary>
    private static IEnumerable<(string Clis, string Folder)> Places(string? home)
    {
        var at = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var claude = home is null && Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } c ? c : Path.Combine(at, ".claude");
        yield return ("Claude Code", Path.Combine(claude, "skills", "agent-tray"));
        yield return ("Codex, opencode, Grok, Qwen Code", Path.Combine(at, ".agents", "skills", "agent-tray"));
        yield return ("Antigravity", Path.Combine(at, ".gemini", "config", "skills", "agent-tray"));
    }

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));
    private static string? Now(string folder) => File.Exists(Path.Combine(folder, "SKILL.md")) ? File.ReadAllText(Path.Combine(folder, "SKILL.md")) : null;

    /// <summary>As Agent Tray left it. A link is to a place that someone else takes care of.</summary>
    private static bool Ours(string folder) => new DirectoryInfo(folder).LinkTarget is null && File.Exists(Path.Combine(folder, Marker)) && Now(folder) is { } text && File.ReadAllText(Path.Combine(folder, Marker)).Trim() == Digest(text);

    public static List<string> Where(string? home = null) => [.. Places(home).Select(p => $"{p.Clis}: " + (Now(p.Folder) is not { } text ? "not installed" : Digest(text) == Digest(Text) ? p.Folder : $"{p.Folder} ({(Ours(p.Folder) ? "of another version" : "changed by you")})"))];

    public static List<string> Install(string? home = null) => [.. Places(home).Select(p =>
    {
        if (Now(p.Folder) is { } text && Digest(text) != Digest(Text) && !Ours(p.Folder)) return $"{p.Clis}: left as it is, because it was changed: {p.Folder}";
        if (new DirectoryInfo(p.Folder).LinkTarget is { } other) return $"{p.Clis}: left as it is, because it is a link to {other}";
        Put(p.Folder);
        return $"{p.Clis}: {p.Folder}";
    })];

    public static List<string> Remove(string? home = null) => [.. Places(home).Select(p =>
    {
        if (Now(p.Folder) is null) return $"{p.Clis}: not installed";
        if (!Ours(p.Folder)) return $"{p.Clis}: left as it is, because it was changed: {p.Folder}";
        foreach (var file in new[] { "SKILL.md", Marker }) File.Delete(Path.Combine(p.Folder, file));
        if (!Directory.EnumerateFileSystemEntries(p.Folder).Any()) Directory.Delete(p.Folder);
        return $"{p.Clis}: removed";
    })];

    /// <summary>The ones that are there, and that nobody changed, become the ones of this version.</summary>
    public static void Refresh(string? home = null)
    {
        foreach (var (_, folder) in Places(home))
        {
            if (Ours(folder) && Digest(Now(folder)!) != Digest(Text)) Put(folder);
            // It ended between one file and the other.
            else if (File.Exists(Path.Combine(folder, Marker)) && new DirectoryInfo(folder).LinkTarget is null && Now(folder) is { } text && Digest(text) == Digest(Text) && !Ours(folder)) Put(folder);
        }
    }

    private static void Put(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), Text);
        File.WriteAllText(Path.Combine(folder, Marker), Digest(Text) + "\n");
    }
}
