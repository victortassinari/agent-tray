using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentTray.Core;

/// <summary>
/// macOS: processes come from libproc and terminals are windows of Terminal.app, driven by AppleScript (the system asks the person once for
/// permission). A positive window is a Terminal window id; a negative one is the process id of a browser, shown and hidden as a whole app.
/// </summary>
public sealed partial class MacDesktop : Desktop
{
    [LibraryImport("libproc")] private static unsafe partial int proc_listallpids(void* buffer, int size);
    [LibraryImport("libproc")] private static unsafe partial int proc_pidinfo(int pid, int flavor, ulong arg, void* buffer, int size);
    [LibraryImport("libSystem")] private static unsafe partial int sysctl(int* name, uint count, void* old, nuint* size, void* value, nuint length);

    // ---------------------------------------------------------------- processes

    public override unsafe Dictionary<int, ProcInfo> Processes()
    {
        var r = new Dictionary<int, ProcInfo>(512);
        var pids = new int[Math.Max(proc_listallpids(null, 0), 0) + 256];
        int n;
        fixed (int* p = pids) n = proc_listallpids(p, pids.Length * sizeof(int));
        var info = stackalloc byte[136]; // struct proc_bsdinfo
        for (var i = 0; i < Math.Min(n, pids.Length); i++)
        {
            if (pids[i] <= 0 || proc_pidinfo(pids[i], 3, 0, info, 136) != 136) continue; // PROC_PIDTBSDINFO; fails for other users
            var exe = Marshal.PtrToStringUTF8((nint)(info + 48)) ?? "";
            // Claude Code runs from a file named after its version: the name it was called by says more.
            if (exe.Length > 0 && char.IsAsciiDigit(exe[0]) && Arguments(pids[i]) is { Args: [var first, ..] }) exe = Path.GetFileName(first);
            r[pids[i]] = new(pids[i], *(int*)(info + 16), exe);
        }
        return r;
    }

    public override unsafe ProcDetails? Details(int pid)
    {
        if (Arguments(pid) is not { } a) return null;
        var info = stackalloc byte[136];
        if (proc_pidinfo(pid, 3, 0, info, 136) != 136) return null;
        var paths = new byte[2352]; // struct proc_vnodepathinfo: the current folder comes first, after 152 bytes of details
        string folder;
        fixed (byte* p = paths) folder = proc_pidinfo(pid, 9, 0, p, paths.Length) == paths.Length ? Marshal.PtrToStringUTF8((nint)(p + 152)) ?? "" : "";
        if (folder.Length == 0) return null;
        // A signed program may hide its environment; the script that started it, its parent, carries the id in its name.
        var id = a.TrayId ?? (Arguments(*(int*)(info + 16)) is { } parent ? IdOfScript(parent.Args) : null);
        return new(a.Args, folder, id, DateTimeOffset.FromUnixTimeSeconds(*(long*)(info + 120)).UtcDateTime, a.ConfigFolder, a.CodexHome);
    }

    internal static string? IdOfScript(List<string> args) => args.FirstOrDefault(x => x.EndsWith(".agent-tray.sh")) is { } s ? Path.GetFileName(s)[..^14] : null;

    private static unsafe (List<string> Args, string? TrayId, string? ConfigFolder, string? CodexHome)? Arguments(int pid)
    {
        var name = stackalloc int[] { 1, 49, pid }; // CTL_KERN, KERN_PROCARGS2
        nuint size = 0;
        if (sysctl(name, 3, null, &size, null, 0) != 0 || size < 5) return null;
        var b = new byte[size];
        fixed (byte* p = b) if (sysctl(name, 3, p, &size, null, 0) != 0) return null;
        return ParseArguments(b.AsSpan(0, (int)size));
    }

    /// <summary>The number of arguments, the path, zeros, the arguments and then the environment.</summary>
    internal static (List<string> Args, string? TrayId, string? ConfigFolder, string? CodexHome)? ParseArguments(ReadOnlySpan<byte> b)
    {
        if (b.Length < 5) return null;
        var count = BitConverter.ToInt32(b);
        b = b[4..];
        var end = b.IndexOf((byte)0);
        if (end < 0) return null;
        b = b[end..];
        while (b.Length > 0 && b[0] == 0) b = b[1..];
        var args = new List<string>();
        string? id = null, config = null, codex = null;
        while (b.Length > 0)
        {
            end = b.IndexOf((byte)0);
            var s = Encoding.UTF8.GetString(end < 0 ? b : b[..end]);
            b = end < 0 ? [] : b[(end + 1)..];
            if (args.Count < count) args.Add(s);
            else if (s.StartsWith("AGENT_TRAY_ID=")) id = s[14..];
            else if (s.StartsWith("CLAUDE_CONFIG_DIR=")) config = s[18..];
            else if (s.StartsWith("CODEX_HOME=")) codex = s[11..];
        }
        return args.Count == 0 ? null : (args, id, config, codex);
    }

    public override unsafe long BootTime()
    {
        var name = stackalloc int[] { 1, 21 }; // CTL_KERN, KERN_BOOTTIME
        var time = stackalloc long[2];
        nuint size = 16;
        return sysctl(name, 2, time, &size, null, 0) == 0 ? time[0] : 0;
    }

    // ---------------------------------------------------------------- windows

    private sealed record TerminalWindow(nint Id, bool Visible, List<string> Titles, List<string> Ttys);
    private readonly Lock _lock = new();
    private List<TerminalWindow> _windows = [];
    private long _read = long.MinValue / 2, _asked;
    private Task? _asking;
    private volatile string? _problem;
    public override string? Problem => _problem;

    /// <summary>
    /// Every window of Terminal.app. Asking takes a tenth of a second, so the answer serves for a moment. The first time it takes until the person
    /// answers the permission question: nobody waits for that, and meanwhile the last answer is what there is.
    /// </summary>
    private List<TerminalWindow> Windows(bool fresh = false)
    {
        Task asking;
        lock (_lock)
        {
            if (!fresh && Environment.TickCount64 - _read < 1500) return _windows;
            if (_asking is null) (_asking, _asked) = (Task.Run(Ask), Environment.TickCount64);
            else if (Environment.TickCount64 - _asked > 2000) return _windows;
            asking = _asking;
        }
        asking.Wait(2000);
        lock (_lock) return _windows;

        void Ask()
        {
            // Asked while it is closed, it would open. In there, "tab" is a tab of the window and not the character.
            const string script = """
                if application "Terminal" is not running then return ""
                set r to ""
                set s to character id 9
                tell application "Terminal"
                  repeat with w in windows
                    try
                      set r to r & (id of w) & s & (visible of w)
                      repeat with t in tabs of w
                        set r to r & s & (tty of t) & s & (custom title of t)
                      end repeat
                      set r to r & linefeed
                    end try
                  end repeat
                end tell
                return r
                """;
            List<TerminalWindow>? found = null;
            try { found = ParseWindows(Script(script)); _problem = null; }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { _problem = e.Message; }
            lock (_lock) (_windows, _read, _asking) = (found ?? _windows, Environment.TickCount64, null);
        }
    }

    private static List<TerminalWindow> ParseWindows(string text)
    {
        var r = new List<TerminalWindow>();
        foreach (var f in text.Split('\n').Select(l => l.Split('\t')))
            if (f.Length >= 2 && nint.TryParse(f[0], out var id))
                r.Add(new(id, f[1] == "true", f.Skip(3).Where((_, i) => i % 2 == 0).ToList(), f.Skip(2).Where((_, i) => i % 2 == 0).ToList()));
        return r;
    }

    private static string Script(string source, bool javascript = false, params string[] args)
    {
        var s = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        if (javascript) { s.ArgumentList.Add("-l"); s.ArgumentList.Add("JavaScript"); }
        s.ArgumentList.Add("-");
        foreach (var a in args) s.ArgumentList.Add(a);
        using var p = Process.Start(s)!;
        p.StandardInput.Write(source);
        p.StandardInput.Close();
        var errors = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        // Long enough for the person to answer the permission question of the first time.
        if (!p.WaitForExit(60_000)) { p.Kill(); throw new InvalidOperationException("Terminal did not answer. If macOS is asking, allow Agent Tray to control it."); }
        if (p.ExitCode == 0) return output.Result;
        throw new InvalidOperationException(errors.Result.Contains("-1743")
            ? "Allow Agent Tray to control Terminal in System Settings, Privacy & Security, Automation." : $"Terminal: {Agent.Short(errors.Result.Trim(), 200)}");
    }

    public override bool ReadsScreen => false;

    public override void Type(nint h, int pid, string line)
    {
        if (h <= 0) h = HostOf(pid);
        if (h <= 0) throw new InvalidOperationException("The window of the terminal was not found.");
        void Do(string text) => Script("on run argv\ntell application \"Terminal\" to do script (item 1 of argv) in selected tab of window id " + h + "\nend run", false, text);
        Do(line);
        Thread.Sleep(500);
        Do(""); // the Enter that came with the text may have been taken as part of it
    }

    private void OnWindow(nint id, string action)
    {
        Script($"tell application \"Terminal\"\n{action.Replace("@", $"window id {id}")}\nend tell");
        lock (_lock) _read = long.MinValue / 2;
    }

    private static string OnApp(nint h, string action) => Script($"ObjC.import('AppKit'); const a = $.NSRunningApplication.runningApplicationWithProcessIdentifier({-h}); {action}", true).Trim();

    private bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }

    public override bool IsWindow(nint h) => h < 0 ? Alive((int)-h) : Windows().Any(w => w.Id == h);
    public override bool IsWindowVisible(nint h) => h < 0 ? OnApp(h, "String(!a.isHidden)") == "true" : Windows().Any(w => w.Id == h && w.Visible);
    public override void Hide(nint h) { if (h < 0) OnApp(h, "a.hide; ''"); else OnWindow(h, "set visible of @ to false"); }
    public override void Show(nint h) { if (h < 0) OnApp(h, "a.unhide; a.activateWithOptions(2); ''"); else OnWindow(h, "set visible of @ to true\nset miniaturized of @ to false\nset index of @ to 1\nactivate"); }
    public override void Close(nint h)
    {
        if (h <= 0) return;
        // With a program inside, Terminal would ask before closing, and nobody may be looking.
        var all = Windows(true);
        var titles = all.FirstOrDefault(w => w.Id == h)?.Titles.Where(t => t.EndsWith(']')).ToHashSet() ?? [];
        var mine = all.Where(w => w.Id == h || w.Titles.Any(titles.Contains)).ToList();
        var ttys = mine.SelectMany(w => w.Ttys).Select(t => t.Replace("/dev/", "")).ToHashSet();
        foreach (var signal in new[] { "HUP", "TERM", "KILL" })
        {
            var inside = Inside(ttys);
            if (inside.Count == 0) break;
            using (var kill = Process.Start(new ProcessStartInfo("/bin/kill", ["-" + signal, .. inside]) { UseShellExecute = false, RedirectStandardError = true })) kill?.WaitForExit(5000);
            for (var n = 0; n < 15 && Inside(ttys).Count > 0; n++) Thread.Sleep(100);
        }
        foreach (var w in mine) OnWindow(w.Id, "close @ saving no");
    }

    /// <summary>What runs in these terminals, except for login, which belongs to the system and ends by itself.</summary>
    private static List<string> Inside(HashSet<string> ttys)
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/ps", ["-axo", "pid=,tty=,comm="]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        return [.. p.StandardOutput.ReadToEnd().Split('\n').Select(l => l.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(f => f.Length == 3 && ttys.Contains(f[1]) && !f[2].EndsWith("login")).Select(f => f[0])];
    }

    public override void OpenTerminal(Store store, string id, string title, string folder, string exe, List<string> args, Dictionary<string, string>? environment = null)
    {
        // A file, and not a line typed into the shell: nothing to escape in AppleScript, and its name tells the session apart.
        var file = store.PathOf("terminals", id + ".agent-tray.sh");
        Store.WriteText(file, ShellScript(id, folder, exe, args, environment: environment));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Script("""
            on run argv
              tell application "Terminal"
                set t to do script "clear; /bin/sh " & quoted form of (item 1 of argv)
                set custom title of t to item 2 of argv
                set title displays custom title of t to true
                activate
              end tell
            end run
            """, false, file, title);
        lock (_lock) _read = long.MinValue / 2;
    }

    public override nint FindTerminal(string mark) => Windows().Where(w => w.Titles.Any(t => t.EndsWith(mark))).MaxBy(w => w.Id)?.Id ?? 0; // Terminal itself may bring back an empty one from before a restart

    public override nint HostOf(int pid)
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/ps", ["-o", "tty=", "-p", pid.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var tty = p.StandardOutput.ReadToEnd().Trim();
        return tty.StartsWith("tty") ? Windows(true).FirstOrDefault(w => w.Ttys.Contains("/dev/" + tty))?.Id ?? 0 : 0;
    }

    // ---------------------------------------------------------------- browser

    public override string? FindBrowser() => new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
        .SelectMany(r => new[] { "Google Chrome", "Microsoft Edge" }.Select(b => $"{r}/{b}.app/Contents/MacOS/{b}")).FirstOrDefault(File.Exists);

    public override nint BrowserWindow(string profileArgument) => -Processes().Values
        .Where(p => p.Exe is "Google Chrome" or "Microsoft Edge").FirstOrDefault(p => Details(p.Pid)?.Args is { } a && a.Contains(profileArgument))?.Pid ?? 0;

    // ---------------------------------------------------------------- starting with the computer

    private static string Plist => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", "com.github.victortassinari.agent-tray.plist");

    public override bool StartsWithComputer
    {
        get => File.Exists(Plist);
        set
        {
            if (!value) { File.Delete(Plist); return; }
            Store.WriteText(Plist, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>Label</key><string>com.github.victortassinari.agent-tray</string>
                  <key>ProgramArguments</key><array><string>{System.Security.SecurityElement.Escape(Environment.ProcessPath)}</string><string>--quiet</string></array>
                  <key>RunAtLoad</key><true/>
                  <key>ProcessType</key><string>Interactive</string>
                </dict></plist>

                """);
        }
    }
}
