using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// Terminals on another computer, by SSH, with the CLI installed there. Nothing of Agent Tray goes to the other side: OpenSSH reads what to run
/// from a file written here, so no command goes through the shell of this computer. Passwords are never kept: use a key.
/// </summary>
public static partial class Remote
{
    public static bool Valid(string host) => Host().IsMatch(host);

    /// <summary>Names in the person's SSH configuration, without the patterns.</summary>
    public static List<string> Hosts(string? home = null)
    {
        var file = Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
        try
        {
            return !File.Exists(file) || Ssh is null ? [] : File.ReadLines(file).Select(l => l.Trim()).Where(l => l.StartsWith("Host ", StringComparison.OrdinalIgnoreCase))
                .SelectMany(l => l[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(h => h.IndexOfAny(['*', '?', '!', '"']) < 0 && Valid(h)).Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The one of Windows first: the one that comes with Git may be ahead in PATH, and it does not use the keys of the Windows agent. AGENT_TRAY_SSH is for who uses another.</summary>
    internal static string? Ssh => Environment.GetEnvironmentVariable("AGENT_TRAY_SSH") is { Length: > 0 } other ? other : Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe") is var own && OperatingSystem.IsWindows() && File.Exists(own) ? own : Programs.Find("ssh");

    private static string FileOf(Store store, string id, string extension) => store.PathOf("remote", $"{id}.{extension}");

    /// <summary>Writes what to run on the other side and returns how to call ssh.</summary>
    public static (string Exe, List<string> Args) Prepare(Store store, SavedSession s, List<string> args)
    {
        if (!Valid(s.Host!)) throw new InvalidOperationException($"This computer name is not valid: {s.Host}");
        var ssh = Ssh ?? throw new InvalidOperationException("ssh was not found in PATH.");
        var file = FileOf(store, s.Id, "conf");
        Store.WriteText(file, Config(Command(s, args)));
        Store.Write(FileOf(store, s.Id, "json"), s, FileJson.Default.SavedSession); // to recognize it if Agent Tray restarts
        return (ssh, ["-F", file, s.Host!]);
    }

    /// <summary>What a terminal opened here is, given its ssh process.</summary>
    public static SavedSession? Of(Store store, string? id) => id is not null && FileOf(store, id, "json") is var f && File.Exists(f) ? Store.Read(f, FileJson.Default.SavedSession) : null;

    internal static string Config(string command) => $"""
        Include ~/.ssh/config
        Host *
          RequestTTY force
          ConnectTimeout 15
          ServerAliveInterval 30
          ServerAliveCountMax 4
          RemoteCommand {command.Replace("%", "%%")}

        """;

    /// <summary>
    /// A login shell, so that the programs of the person are in PATH. Claude Code gets its conversation id from here, so the first time starts it
    /// and the next ones resume it.
    /// </summary>
    internal static string Command(SavedSession s, List<string> args)
    {
        var run = string.Join(' ', (string.IsNullOrEmpty(s.Account) ? [Cli.Get(s.Cli).Program] : Accounts.Before(s.Account).Prepend("cswap")).Select(Quote));
        if (s.Cli == Cli.Shell) return Shell($"cd {Folder(s.Folder)}; exec \"${{SHELL:-/bin/sh}}\" -l");
        var rest = string.Concat(args.Select(a => " " + Quote(a)));
        var start = s is { Cli: "claude", SessionId: { } id }
            ? $"if ls \"${{CLAUDE_CONFIG_DIR:-$HOME/.claude}}\"/projects/*/{Id(id)}.jsonl >/dev/null 2>&1; then exec {run} --resume {id}{rest}; else exec {run} --session-id {id}{rest}; fi"
            : $"exec {run}{rest}";
        return Shell($"PATH=\"$HOME/.local/bin:$PATH\"; export PATH; cd {Folder(s.Folder)} && {start}");
    }

    private static string Shell(string command)
    {
        if (command.Any(char.IsControl)) throw new InvalidOperationException("An argument has a character that is not allowed.");
        return $"exec \"${{SHELL:-/bin/sh}}\" -lc {Quote(command)}";
    }

    private static string Id(string id) => Guid.TryParse(id, out _) ? id : throw new InvalidOperationException("The conversation id is not valid.");
    private static string Folder(string f) => f is "" or "~" ? "\"$HOME\"" : f.StartsWith("~/") ? "\"$HOME\"/" + Quote(f[2..]) : Quote(f);
    internal static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    [GeneratedRegex(@"^(ssh://)?\w[\w.@:-]*$")] private static partial Regex Host();
}
