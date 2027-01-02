using System.Diagnostics;

namespace AgentTray.Core;

/// <summary>
/// Browsers that a tool of an agent opened and left behind. Only the ones with a profile that such a tool made are ever looked at: the browser of the person has another
/// profile, or none in its command line, and is never touched.
/// </summary>
internal static class Leftovers
{
    private const string Data = "--user-data-dir=";
    private static readonly TimeSpan Young = TimeSpan.FromMinutes(10);
    /// <summary>How long nobody uses one that was left behind, before it is closed.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

    private static bool IsBrowser(string exe) => exe.Contains("chrom", StringComparison.OrdinalIgnoreCase) || exe.StartsWith("msedge", StringComparison.OrdinalIgnoreCase) || exe.StartsWith("headless_shell", StringComparison.OrdinalIgnoreCase);

    private static string? Profile(ProcDetails d) => d.Args.Any(a => a.StartsWith("--type=", StringComparison.Ordinal)) ? null : d.Args.FirstOrDefault(a => a.StartsWith(Data, StringComparison.Ordinal))?[Data.Length..].Trim('"');

    /// <summary>A throwaway profile of Playwright or Puppeteer, or the one that the MCP of Playwright keeps.</summary>
    internal static bool OfTool(string profile)
    {
        var parts = profile.Split('/', '\\').Where(p => p.Length > 0).ToList();
        return parts.Count > 1 && (parts[^1].StartsWith("playwright_", StringComparison.Ordinal) || parts[^1].StartsWith("puppeteer_dev_", StringComparison.Ordinal) || parts[..^1].Contains("ms-playwright-mcp"));
    }

    /// <summary>Browsers of those tools whose program ended without closing them.</summary>
    internal static List<(int Pid, DateTime Started, string Argument, int Port)> Orphans(Dictionary<int, ProcInfo> all, Func<int, ProcDetails?> details, DateTime now)
    {
        List<(int, DateTime, string, int)> left = [];
        foreach (var p in all.Values.Where(p => IsBrowser(p.Exe)))
        {
            if (details(p.Pid) is not { } d || Profile(d) is not { } profile || !OfTool(profile) || now - d.Started.ToUniversalTime() < Young) continue;
            // A process that began after it only has the number that its parent had.
            var gone = p.Parent <= 1 || !all.ContainsKey(p.Parent) || details(p.Parent) is { } parent && parent.Started.ToUniversalTime() > d.Started.ToUniversalTime();
            if (gone && Port(d, profile) is { } port) left.Add((p.Pid, d.Started, Data + profile, port));
        }
        return left;
    }

    /// <summary>The port that drives it, 0 for none, or null when it has one that cannot be told.</summary>
    private static int? Port(ProcDetails d, string profile)
    {
        const string name = "--remote-debugging-port=";
        if (d.Args.FirstOrDefault(a => a.StartsWith(name, StringComparison.Ordinal)) is not { } asked) return 0;
        if (int.TryParse(asked[name.Length..], out var n) && n > 0) return n;
        try { return int.TryParse(File.ReadLines(Path.Combine(profile, "DevToolsActivePort")).FirstOrDefault(), out n) && n > 0 ? n : null; } // it chose one
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The Chromes of the skill real-browser, by the folder of their profile, with the port that drives each one.</summary>
    internal static List<(string Profile, int Port, int Pid, DateTime Started)> Driven(Dictionary<int, ProcInfo> all, Func<int, ProcDetails?> details, string folder)
    {
        List<(string, int, int, DateTime)> found = [];
        foreach (var p in all.Values.Where(p => IsBrowser(p.Exe)))
            if (details(p.Pid) is { } d && Profile(d) is { } profile && Path.IsPathFullyQualified(profile) && Path.GetDirectoryName(profile) is { } above && Path.GetFullPath(above).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)
                && d.Args.FirstOrDefault(a => a.StartsWith("--remote-debugging-port=", StringComparison.Ordinal)) is { } port && int.TryParse(port.Split('=')[1], out var n)) found.Add((profile, n, p.Pid, d.Started));
        return found;
    }

    /// <summary>Ends it with what it started, if it is still that one.</summary>
    internal static bool End(int pid, DateTime started)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (Math.Abs((p.StartTime.ToUniversalTime() - started.ToUniversalTime()).TotalSeconds) > 2) return false;
            p.Kill(true);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { return false; }
    }
}
