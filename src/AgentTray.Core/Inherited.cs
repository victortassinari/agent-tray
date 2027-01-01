namespace AgentTray.Core;

/// <summary>
/// Agent Tray started from inside a session (installed or started again by an agent, for example) inherits what identifies that session, and would give it to
/// every terminal it opens: its account, above all. What the person set for good in the system stays.
/// </summary>
public static class Inherited
{
    private const string Config = "CLAUDE_CONFIG_DIR";
    private static readonly string[] Marks = ["CLAUDECODE", "AGENT_TRAY_ID", "AGENT_TRAY_AGENT"];
    private static readonly string[] Names = [.. Marks, "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_SSE_PORT", Config, CodexAccounts.Variable];

    /// <summary>To be called before anything reads the environment.</summary>
    public static void Clean()
    {
        foreach (var (name, value) in Changes(Environment.GetEnvironmentVariable, Lasting, OperatingSystem.IsWindows())) Environment.SetEnvironmentVariable(name, value);
    }

    private static string? Lasting(string name) =>
        Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);

    /// <summary>
    /// What each variable goes back to; null takes it away. Only on Windows can one ask what was set for good (<paramref name="lasting"/>). On the others it may
    /// come from a file of the shell, so the folder of Claude Code only goes away when it is the one of an account of claude-swap, and the one of Codex
    /// when it is of an account made here.
    /// </summary>
    internal static Dictionary<string, string?> Changes(Func<string, string?> now, Func<string, string?> lasting, bool windows)
    {
        var account = Accounts.IsFolder(now(Config));
        var codex = CodexAccounts.IsFolder(now(CodexAccounts.Variable));
        if (!account && !codex && !Marks.Any(n => now(n) is { Length: > 0 })) return [];
        return Names.Where(n => now(n) is not null && (windows || (n != Config || account) && (n != CodexAccounts.Variable || codex))).Select(n => (Name: n, Value: windows ? lasting(n) : null))
            .Where(x => x.Value != now(x.Name)).ToDictionary(x => x.Name, x => x.Value);
    }
}
