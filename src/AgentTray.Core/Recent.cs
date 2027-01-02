using System.Text.Json;

namespace AgentTray.Core;

/// <summary>Past Claude Code conversations, to bring one into the tray.</summary>
public static class Recent
{
    private static string Root => Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "projects");

    /// <summary>Where Claude Code keeps its conversations, with the accounts of claude-swap.</summary>
    internal static IEnumerable<string> Roots => Accounts.Projects().Prepend(Root);

    public static List<RecentSession> Claude(int max, string? root = null)
    {
        root ??= Root;
        if (!Directory.Exists(root)) return [];
        var files = new DirectoryInfo(root).EnumerateDirectories().SelectMany(d => d.EnumerateFiles("*.jsonl")).OrderByDescending(f => f.LastWriteTimeUtc).Take(max * 3);
        var r = new List<RecentSession>();
        foreach (var f in files)
        {
            if (r.Count == max) break;
            try { if (Read(f) is { } s) r.Add(s); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return r;
    }

    /// <summary>Whether there is something to resume. Claude Code ends with an error when there is not, as in a session closed before its first message.</summary>
    public static bool Exists(string folder, string? sessionId, string? root = null)
    {
        var name = new string(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        return (root is null ? Roots : [root]).Where(Directory.Exists).Any(r => sessionId is not null
            ? Directory.EnumerateDirectories(r).Any(d => File.Exists(Path.Combine(d, sessionId + ".jsonl")))
            : Directory.Exists(Path.Combine(r, name)) && Directory.EnumerateFiles(Path.Combine(r, name), "*.jsonl").Any());
    }

    /// <summary>Where a conversation of Claude Code was, from its own record. Null when it is not known.</summary>
    internal static string? FolderOf(string sessionId)
    {
        if (!sessionId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        try
        {
            return Roots.Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories).Select(d => new FileInfo(Path.Combine(d, sessionId + ".jsonl"))).Where(f => f.Exists).Select(f => Read(f)?.Folder).FirstOrDefault(f => f is { Length: > 0 });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads only the start and the end of the file: a long conversation has hundreds of megabytes.</summary>
    private static RecentSession? Read(FileInfo f)
    {
        const int size = 64 * 1024;
        string? folder = null, title = null, first = null;
        using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        foreach (var start in s.Length > 2 * size ? new[] { 0, s.Length - size } : [0L])
        {
            s.Position = start;
            var buffer = new byte[start == 0 ? Math.Min(s.Length, 2 * size) : size];
            var n = s.ReadAtLeast(buffer, buffer.Length, false);
            foreach (var line in System.Text.Encoding.UTF8.GetString(buffer, 0, n).Split('\n'))
            {
                if (line.Length < 2 || line[0] != '{') continue;
                try
                {
                    using var j = JsonDocument.Parse(line);
                    var e = j.RootElement;
                    string? Get(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    if (e.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return null;
                    folder ??= Get(e, "cwd");
                    title = Get(e, "customTitle") ?? Get(e, "aiTitle") ?? title;
                    if (first is null && Get(e, "type") == "user" && e.TryGetProperty("message", out var m) && Get(m, "content") is { } t && !t.StartsWith('<')) first = t;
                }
                catch (JsonException) { /* cut in the middle */ }
            }
        }
        if (folder is null || (title ?? first) is not { } name) return null;
        return new() { SessionId = Path.GetFileNameWithoutExtension(f.Name), Folder = folder, Title = Agent.Short(name.ReplaceLineEndings(" ").Trim(), 90), At = f.LastWriteTime };
    }
}
