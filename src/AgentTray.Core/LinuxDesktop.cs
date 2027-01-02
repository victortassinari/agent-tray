using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentTray.Core;

/// <summary>
/// Linux: no program may hide the window of another on Wayland, so each terminal lives in a tmux of ours and a window is only a view of it. Hiding
/// closes the view, showing opens another, and on a server without a screen <c>atray attach</c> does the same. A positive window is the id of the
/// terminal; a negative one is the process id of a browser.
/// </summary>
public sealed partial class LinuxDesktop : Desktop
{
    [LibraryImport("libc")] private static partial long sysconf(int name);

    // ---------------------------------------------------------------- processes

    public override Dictionary<int, ProcInfo> Processes()
    {
        var r = new Dictionary<int, ProcInfo>(512);
        foreach (var d in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(d), out var pid) || Stat(pid) is not { } s) continue;
            var exe = s.Name;
            // Node names its main thread, and Claude Code may run from a file named after its version: the name it was called by says more.
            if ((exe.EndsWith("MainThread") || exe.Length > 0 && char.IsAsciiDigit(exe[0])) && Strings(pid, "cmdline") is [var first, ..]) exe = Path.GetFileName(first);
            r[pid] = new(pid, s.Parent, exe);
        }
        return r;
    }

    public override ProcDetails? Details(int pid)
    {
        if (Stat(pid) is not { } s || Strings(pid, "cmdline") is not { Count: > 0 } args || Strings(pid, "environ") is not { } env) return null;
        string? folder;
        try { folder = new FileInfo($"/proc/{pid}/cwd").LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (folder is null) return null;
        string? Get(string name) => env.FirstOrDefault(x => x.StartsWith(name)) is { } v && v.Length > name.Length ? v[name.Length..] : null;
        return new(args, folder, Get("AGENT_TRAY_ID="), DateTimeOffset.FromUnixTimeMilliseconds(BootTime() * 1000 + s.Started * 1000 / Math.Max(sysconf(2), 1)).UtcDateTime, Get("CLAUDE_CONFIG_DIR="), Get("CODEX_HOME="));
    }

    private static (string Name, int Parent, long Started)? Stat(int pid)
    {
        try { return ParseStat(File.ReadAllText($"/proc/{pid}/stat")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // it has just ended
    }

    /// <summary>The name is between parentheses, and may have some inside.</summary>
    internal static (string Name, int Parent, long Started)? ParseStat(string text)
    {
        int a = text.IndexOf('('), b = text.LastIndexOf(')');
        if (a < 0 || b < a) return null;
        var f = text[(b + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return f.Length > 19 && int.TryParse(f[1], out var parent) && long.TryParse(f[19], out var started) ? (text[(a + 1)..b], parent, started) : null;
    }

    private static List<string>? Strings(int pid, string file)
    {
        try
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes($"/proc/{pid}/{file}"));
            return text.Length == 0 ? [] : [.. text.TrimEnd('\0').Split('\0')];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private long _boot;
    public override long BootTime() => _boot != 0 ? _boot : _boot = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("btime ")) is { } l && long.TryParse(l[6..], out var t) ? t : 0;

    // ---------------------------------------------------------------- terminals

    /// <summary>A server of ours, apart from the tmux of the person.</summary>
    private static string Socket => "agent-tray" + (Environment.GetEnvironmentVariable("AGENT_TRAY_HOME") is { Length: > 0 } h ? "-" + Store.KeyOf(h) : "");

    public override bool HasScreen => Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } || Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 };
    public override bool OpensHidden => true;
    public override int? TerminalServer()
    {
        if (Programs.Find("tmux") is null) return 0;
        var (code, output, error) = Tmux("list-sessions", "-F", "#{pid}");
        if (code == 0) return int.TryParse(output.Split('\n')[0], out var pid) ? pid : null;
        return error.Contains("no server running") || error.Contains("No such file") ? 0 : null;
    }

    internal const string Config = """
        set -g status off
        set -g mouse on
        set -g history-limit 50000
        set -g default-terminal "tmux-256color"
        set -ga terminal-overrides ",*:Tc"
        set -g focus-events on
        set -g set-titles on
        set -g set-titles-string "#{@title}"
        set -sg escape-time 10
        set -s set-clipboard on
        set -sq extended-keys on
        # Every key belongs to the program inside, but one: Ctrl+] closes the view and leaves it running.
        set -g prefix None
        unbind -a
        bind -n C-] detach-client

        """;

    private static ProcessStartInfo Start(string exe, IEnumerable<string> args)
    {
        var s = new ProcessStartInfo(exe, args) { UseShellExecute = false };
        s.Environment.Remove("TMUX"); // it refuses to run inside another
        return s;
    }

    private static string TmuxExe => Programs.Find("tmux") ?? throw new InvalidOperationException("tmux was not found. Install it with your package manager: it keeps the terminals open.");

    private static (int Code, string Output, string Error) Tmux(params string[] args)
    {
        var s = Start(TmuxExe, ["-L", Socket, .. args]);
        s.RedirectStandardOutput = s.RedirectStandardError = true;
        using var p = Process.Start(s)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output, error.Result.Trim());
    }

    private readonly Lock _lock = new();
    private Dictionary<string, bool> _open = [];
    private long _read = long.MinValue / 2;

    /// <summary>Terminals of ours, and whether someone is seeing each. The answer serves for a moment.</summary>
    private Dictionary<string, bool> Open(bool fresh = false)
    {
        lock (_lock)
        {
            if (!fresh && Environment.TickCount64 - _read < 1000) return _open;
            _open = Programs.Find("tmux") is null ? [] : ParseSessions(Tmux("list-sessions", "-F", "#{session_name} #{session_attached}").Output);
            _read = Environment.TickCount64;
            return _open;
        }
    }

    internal static Dictionary<string, bool> ParseSessions(string text) => text.Split('\n').Select(l => l.Trim().Split(' ')).Where(f => f.Length == 2 && Store.IsId(f[0])).ToDictionary(f => f[0], f => f[1] != "0");

    private void Forget() { lock (_lock) _read = long.MinValue / 2; }

    internal static nint WindowOf(string id) => Convert.ToInt32(id, 16) + 1;
    internal static string IdOf(nint window) => (window - 1).ToString("x6");

    public override bool IsWindow(nint h) => h < 0 ? Stat((int)-h) is not null : Open().ContainsKey(IdOf(h));
    public override bool IsWindowVisible(nint h) => h < 0 || Open().GetValueOrDefault(IdOf(h));

    public override void Show(nint h)
    {
        if (h < 0)
        {
            // Asked again, the browser that has this profile opens a window in front.
            if (Details((int)-h) is { } d) Process.Start(Start(d.Args[0], d.Args.Where(a => a.StartsWith("--user-data-dir="))))?.Dispose();
            return;
        }
        var id = IdOf(h);
        if (!HasScreen) throw new InvalidOperationException($"There is no screen here. See it with: atray attach {id}");
        var (exe, before) = Emulator() ?? throw new InvalidOperationException("No terminal program was found. Set the TERMINAL variable to yours.");
        Tmux("detach-client", "-s", "=" + id); // a window cannot be brought to the front everywhere, but a new one opens there
        Process.Start(Start(exe, [.. before, TmuxExe, .. Attach(id)]))?.Dispose();
        for (var i = 0; i < 50 && !Open(true).GetValueOrDefault(id); i++) Thread.Sleep(100);
    }

    public override void Hide(nint h)
    {
        if (h < 0) throw new InvalidOperationException("On Linux a browser cannot be hidden. Close its window: its logins stay.");
        Tmux("detach-client", "-s", "=" + IdOf(h));
        Forget();
    }

    public override void Close(nint h) { if (h > 0) { Tmux("kill-session", "-t", "=" + IdOf(h)); Forget(); } }

    public override void Type(nint h, int pid, string line)
    {
        if (h <= 0) throw new InvalidOperationException("Only a terminal opened by Agent Tray can receive messages here.");
        var id = $"={IdOf(h)}:";
        if (Tmux("send-keys", "-t", id, "-l", "--", line) is { Code: not 0 } r) throw new InvalidOperationException($"tmux: {Agent.Short(r.Error, 200)}");
        Thread.Sleep(500); // an Enter that comes along with the text would be part of it
        Tmux("send-keys", "-t", id, "Enter");
    }

    public override Slipped Slip(nint h, int pid, string cli, string line)
    {
        if (h <= 0) return Slipped.NotNow;
        var id = $"={IdOf(h)}:";
        return MidTurn.Say(cli, line, () => Screen(h, pid), () => Caret(h, pid), text => Tmux("send-keys", "-t", id, "-l", "--", text), () => Tmux("send-keys", "-t", id, "Enter"));
    }

    public override bool Trust(nint h, int pid)
    {
        if (h <= 0) return false;
        var id = $"={IdOf(h)}:";
        return TrustQuestion.Answer(() => Tmux("capture-pane", "-p", "-t", id).Output, down => Tmux("send-keys", "-t", id, down ? "Down" : "Up"), () => Tmux("send-keys", "-t", id, "Enter"), () => Tmux("send-keys", "-t", id, "-l", "y"));
    }

    public override bool Retry(nint h, int pid) => h > 0 && ScreenState.HeldElsewhere(Screen(h, pid)) && Tmux("send-keys", "-t", $"={IdOf(h)}:", "-l", "r").Code == 0;

    public override bool Escape(nint h, int pid, string cli) => h > 0 && ScreenState.Stop(cli, () => Screen(h, pid), () => Caret(h, pid), () => Tmux("send-keys", "-t", $"={IdOf(h)}:", "Escape"));

    public override string Screen(nint h, int pid) => h <= 0 ? "" : Tmux("capture-pane", "-p", "-t", $"={IdOf(h)}:").Output;

    public override (int Column, string Above, string Line)? Caret(nint h, int pid)
    {
        if (h <= 0 || Tmux("display-message", "-p", "-t", $"={IdOf(h)}:", "#{cursor_x} #{cursor_y}") is not { Code: 0 } r || r.Output.Trim().Split(' ') is not [var a, var b] || !int.TryParse(a, out var x) || !int.TryParse(b, out var y)) return null;
        var lines = Screen(h, pid).Split('\n');
        return y < lines.Length ? (x, y > 0 ? lines[y - 1] : "", lines[y]) : null;
    }

    public override bool Answer(nint h, int pid, string print, bool yes)
    {
        if (h <= 0) return false;
        var id = $"={IdOf(h)}:";
        return ScreenQuestion.Answer(() => Screen(h, pid), down => Tmux("send-keys", "-t", id, down ? "Down" : "Up"), () => Tmux("send-keys", "-t", id, "Enter"), print, yes);
    }

    public override bool AnswerAlways(nint h, int pid, string print, int which)
    {
        if (h <= 0) return false;
        var id = $"={IdOf(h)}:";
        return ScreenQuestion.AnswerAlways(() => Screen(h, pid), down => Tmux("send-keys", "-t", id, down ? "Down" : "Up"), () => Tmux("send-keys", "-t", id, "Enter"), print, which);
    }

    public override Filled Fill(nint h, int pid, string print, string value, string cli)
    {
        if (h <= 0) return Filled.No;
        var id = $"={IdOf(h)}:";
        return SecretField.Fill(cli, () => Screen(h, pid), () => Caret(h, pid), text =>
        {
            // By the input of tmux: what is in the arguments of a program, any other may read.
            var name = $"at-{Guid.NewGuid():N}";
            var s = Start(TmuxExe, ["-L", Socket, "load-buffer", "-b", name, "-"]);
            (s.RedirectStandardInput, s.RedirectStandardError, s.StandardInputEncoding) = (true, true, new UTF8Encoding(false));
            using var p = Process.Start(s)!;
            p.StandardInput.Write(text);
            p.StandardInput.Close();
            p.WaitForExit();
            if (p.ExitCode == 0 && Tmux("paste-buffer", "-d", "-r", "-b", name, "-t", id).Code == 0) return true;
            Tmux("delete-buffer", "-b", name);
            return false;
        }, () => Tmux("send-keys", "-t", id, "Enter").Code == 0, print, value);
    }

    public override bool Choose(nint h, int pid, string print, int option, string cli = "claude")
    {
        if (h <= 0) return false;
        void Key(string key) => Tmux("send-keys", "-t", $"={IdOf(h)}:", key);
        return ScreenChoice.Answer(() => Screen(h, pid), down => Key(down ? "Down" : "Up"), () => Key("Enter"), () => Key("Escape"), print, option, cli: cli, key: k => Key(k == "Esc" ? "Escape" : k));
    }

    private static string[] Attach(string id) => ["-L", Socket, "attach-session", "-t", "=" + id];

    public override (string Exe, List<string> Args)? AttachCommand(string id) => Open(true).ContainsKey(id) ? (TmuxExe, [.. Attach(id)]) : null;

    /// <summary>How each terminal program is told what to run.</summary>
    private static readonly (string Program, string[] Before)[] Emulators =
    [
        ("ptyxis", ["--new-window", "--"]), ("kgx", ["--"]), ("gnome-terminal", ["--"]), ("konsole", ["-e"]), ("xfce4-terminal", ["-x"]), ("mate-terminal", ["-x"]), ("tilix", ["-e"]),
        ("kitty", []), ("ghostty", ["-e"]), ("alacritty", ["-e"]), ("foot", []), ("wezterm", ["start", "--"]), ("x-terminal-emulator", ["-e"]), ("xterm", ["-e"]),
    ];

    private static (string Exe, string[] Before)? Emulator()
    {
        if (Environment.GetEnvironmentVariable("TERMINAL") is { Length: > 0 } own && (Path.IsPathFullyQualified(own) && File.Exists(own) ? own : Programs.Find(own)) is { } chosen)
            return (chosen, Emulators.FirstOrDefault(e => e.Program == Path.GetFileName(own)).Before ?? ["-e"]);
        foreach (var (program, before) in Emulators) if (Programs.Find(program) is { } exe) return (exe, before);
        return null;
    }

    public override void OpenTerminal(Store store, string id, string title, string folder, string exe, List<string> args, Dictionary<string, string>? environment = null)
    {
        var (script, config) = (store.PathOf("terminals", id + ".agent-tray.sh"), store.PathOf("terminals", "tmux.conf"));
        Store.WriteText(script, ShellScript(id, folder, exe, args, hold: true, environment: environment));
        Store.WriteText(config, Config);
        var (code, _, error) = Tmux("-f", config, "new-session", "-d", "-s", id, "-x", "120", "-y", "32", "-c", folder, "/bin/sh", script);
        if (code != 0) throw new InvalidOperationException($"tmux: {Agent.Short(error, 200)}");
        Tmux("set-option", "-t", "=" + id + ":", "@title", title);
        Forget();
    }

    public override nint FindTerminal(string mark) => mark.Trim('[', ']') is var id && Store.IsId(id) && Open().ContainsKey(id) ? WindowOf(id) : 0;

    /// <summary>Terminals opened elsewhere are only listed.</summary>
    public override nint HostOf(int pid) => 0;

    // ---------------------------------------------------------------- browser

    public override string? FindBrowser() => new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge", "microsoft-edge-stable" }.Select(Programs.Find).FirstOrDefault(f => f is not null);

    public override nint BrowserWindow(string profileArgument) => -Processes().Values.Where(p => p.Exe.StartsWith("chrom") || p.Exe.StartsWith("msedge"))
        .FirstOrDefault(p => Details(p.Pid)?.Args is { } a && a.Contains(profileArgument) && !a.Any(x => x.StartsWith("--type=")))?.Pid ?? 0;

    // ---------------------------------------------------------------- starting with the computer

    private static string Settings => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    private static string Entry => Path.Combine(Settings, "autostart", "agent-tray.desktop");
    private static string Unit => Path.Combine(Settings, "systemd", "user", "agent-tray.service");
    private static string Wanted => Path.Combine(Settings, "systemd", "user", "default.target.wants", "agent-tray.service");

    /// <summary>With a screen it starts with the session of the person; on a server, with the machine.</summary>
    public override bool StartsWithComputer
    {
        get => File.Exists(Entry) || File.Exists(Wanted);
        set
        {
            // On a new server these folders do not exist yet.
            foreach (var f in new[] { Entry, Wanted }) if (Directory.Exists(Path.GetDirectoryName(f))) File.Delete(f);
            if (!value) return;
            var exe = Path.Combine(AppContext.BaseDirectory, "AgentTray");
            if (HasScreen)
            {
                Store.WriteText(Entry, $"[Desktop Entry]\nType=Application\nName=Agent Tray\nExec=\"{exe}\" --quiet\nIcon={Path.Combine(AppContext.BaseDirectory, "assets", "agent-tray.png")}\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
                return;
            }
            // Only the main process ends with the service: the terminals go on.
            Store.WriteText(Unit, $"[Unit]\nDescription=Agent Tray\n\n[Service]\nExecStart=\"{exe}\" --quiet\n{string.Concat(Around().Select(v => $"Environment=\"{v.Name}={v.Value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%")}\"\n"))}KillMode=process\nRestart=on-failure\n\n[Install]\nWantedBy=default.target\n");
            Directory.CreateDirectory(Path.GetDirectoryName(Wanted)!);
            File.CreateSymbolicLink(Wanted, Unit);
            // Without it the services of a person only start when they sign in.
            foreach (var (program, args) in new (string, string[])[] { ("loginctl", ["enable-linger"]), ("systemctl", ["--user", "daemon-reload"]) })
                try { Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false, RedirectStandardError = true })?.Dispose(); } catch (Win32Exception) { }
        }
    }

    /// <summary>At the start of the machine there is no shell of the person, and so the CLIs that only their PATH knows would not be found.</summary>
    private static IEnumerable<(string Name, string Value)> Around()
    {
        if (Environment.GetEnvironmentVariable("PATH") is { Length: > 0 } path && !path.Any(char.IsControl)) yield return ("PATH", path);
        yield return ("LANG", Environment.GetEnvironmentVariable("LANG") is { } lang && lang.Contains("UTF", StringComparison.OrdinalIgnoreCase) && !lang.Any(char.IsControl) ? lang : "C.UTF-8");
    }
}
