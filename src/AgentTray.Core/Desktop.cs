using System.Diagnostics;
using Microsoft.Win32;

namespace AgentTray.Core;

public sealed record ProcInfo(int Pid, int Parent, string Exe);

/// <summary>What a process was started with (same user only).</summary>
public sealed record ProcDetails(List<string> Args, string Folder, string? TrayId, DateTime Started, string? ConfigFolder = null, string? CodexHome = null);

/// <summary>What changes from one system to the other: processes, windows and starting with the computer. A window is a number that only its system understands.</summary>
public abstract class Desktop
{
    public static Desktop Current { get; } = OperatingSystem.IsMacOS() ? new MacDesktop() : OperatingSystem.IsLinux() ? new LinuxDesktop() : new WindowsDesktop();

    public abstract Dictionary<int, ProcInfo> Processes();
    /// <summary>Null if it cannot be read.</summary>
    public abstract ProcDetails? Details(int pid);
    /// <summary>When the computer started, in Unix seconds.</summary>
    public abstract long BootTime();

    public abstract bool IsWindow(nint h);
    public abstract bool IsWindowVisible(nint h);
    /// <summary>The person has it in front of them. When it cannot be known, it is so.</summary>
    public virtual bool InFront(nint h) => true;
    public abstract void Show(nint h);
    public abstract void Hide(nint h);
    /// <summary>Asks the window to close, as its close button does.</summary>
    public abstract void Close(nint h);

    /// <summary>Opens a terminal window running the program, with the mark in the title.</summary>
    public abstract void OpenTerminal(Store store, string id, string title, string folder, string exe, List<string> args, Dictionary<string, string>? environment = null);
    /// <summary>Types a line in the terminal and presses Enter. <paramref name="window"/> may be 0 for one opened elsewhere.</summary>
    public abstract void Type(nint window, int pid, string line);
    /// <summary>Types a line in a CLI that is in the middle of a turn, only if that is safe. A system that cannot see the screen never does it.</summary>
    public virtual Slipped Slip(nint window, int pid, string cli, string line) => Slipped.NotNow;
    /// <summary>Says yes if Claude Code is asking whether to trust the folder. False: it is not asking, or this system cannot tell.</summary>
    public virtual bool Trust(nint window, int pid) => false;
    /// <summary>Codex says that another app holds the conversation: tries again. False when that is not on its screen.</summary>
    public virtual bool Retry(nint window, int pid) => false;
    /// <summary>Whether <see cref="Screen"/> works here.</summary>
    public virtual bool ReadsScreen => true;
    /// <summary>What the terminal shows now, or nothing where this system cannot tell.</summary>
    public virtual string Screen(nint window, int pid) => "";
    /// <summary>The same for several at once, by process.</summary>
    public virtual Dictionary<int, string> Screens(List<(nint Window, int Pid)> all) => all.ToDictionary(x => x.Pid, x => Screen(x.Window, x.Pid));
    /// <summary>Where the cursor is: its column, that line and the one above. Null where this system cannot tell.</summary>
    public virtual (int Column, string Above, string Line)? Caret(nint window, int pid) => null;
    /// <summary>Answers the question with this print, if it is still the one on the screen. True when it went away.</summary>
    public virtual bool Answer(nint window, int pid, string print, bool yes) => false;
    /// <summary>Gives it the yes with this number, of the ones that last.</summary>
    public virtual bool AnswerAlways(nint window, int pid, string print, int which) => false;
    /// <summary>Types a password in the field with this print, if it still is the one on the screen. It is never an argument of a program.</summary>
    public virtual Filled Fill(nint window, int pid, string print, string value, string cli) => Filled.No;
    /// <summary>Chooses in the question with this print, from 1; 0 leaves it. False when it is not there anymore.</summary>
    public virtual bool Choose(nint window, int pid, string print, int option, string cli = "claude") => false;
    /// <summary>The terminal window whose title ends with the mark, even hidden, or 0.</summary>
    /// <summary>Presses Esc once in a CLI that is at work: that ends its turn. False when it is not at work, or its screen cannot be read.</summary>
    public virtual bool Escape(nint window, int pid, string cli) => false;
    public abstract nint FindTerminal(string mark);
    /// <summary>The terminal window where this process runs, or 0.</summary>
    public abstract nint HostOf(int pid);

    public abstract string? FindBrowser();
    /// <summary>The window of the browser started with this argument, or 0.</summary>
    public abstract nint BrowserWindow(string profileArgument);
    /// <summary>Asks the browser started with this argument to end by itself, as a person would: what it keeps is saved.</summary>
    public virtual void CloseBrowser(string profileArgument)
    {
        if (BrowserWindow(profileArgument) is < 0 and var h) using (var p = Process.Start("/bin/kill", ["-TERM", (-h).ToString()])) p.WaitForExit(5000);
    }
    /// <summary>What its windows show, and whether the person has one of them in front. A system that cannot tell says that it is in front.</summary>
    public virtual (string Titles, bool InFront) BrowserUse(string profileArgument) => ("", true);

    public abstract bool StartsWithComputer { get; set; }

    /// <summary>False on a server: there is nowhere to show a window.</summary>
    /// <summary>What the person has to solve for windows to be shown and hidden.</summary>
    public virtual string? Problem => null;
    public virtual bool HasScreen => true;
    /// <summary>Opens an address in the browser that the person uses.</summary>
    public static void Browse(string address)
    {
        string? page = null;
        // Outside Windows everybody in the computer sees the arguments of every program. A code goes in a page that only this person reads, in a place where a browser in a box gets to.
        if (!OperatingSystem.IsWindows() && address.Contains('#'))
            try
            {
                page = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), $"agent-tray-{Guid.NewGuid():N}.html");
                using (var f = new FileStream(page, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
                    f.Write(System.Text.Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><meta name=referrer content=no-referrer><meta http-equiv=refresh content=\"0;url={System.Net.WebUtility.HtmlEncode(address)}\"><title>Agent Tray</title>"));
                address = page;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; /* the address is on the screen */ }
        try { Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo(address) { UseShellExecute = true } : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open", [address]) { RedirectStandardOutput = true, RedirectStandardError = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { /* the address is on the screen */ }
        if (page is null) return;
        // Who called may be about to end: a program of the system takes the page away when the browser has read it.
        try { Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "sleep 20; rm -f \"$1\"", "sh", page]) { RedirectStandardOutput = true, RedirectStandardError = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { File.Delete(page); }
    }
    /// <summary>A terminal starts without a window, which comes with <see cref="Show"/>.</summary>
    public virtual bool OpensHidden => false;
    /// <summary>The process that every terminal opened here runs under, where there is one. 0 when there is none, and null when it is not known.</summary>
    public virtual int? TerminalServer() => 0;
    /// <summary>Whether this argument reaches the program as it is, on the way that <see cref="OpenTerminal"/> takes.</summary>
    public virtual bool Fits(string exe, string argument) => true;
    /// <summary>How to see a terminal inside the one where the person already is, or null where that does not exist.</summary>
    public virtual (string Exe, List<string> Args)? AttachCommand(string id) => null;

    /// <summary>What a terminal of macOS or Linux runs. A file, so that nothing needs escaping on the way. <paramref name="hold"/> keeps an error on the screen.</summary>
    internal static string ShellScript(string id, string folder, string exe, List<string> args, bool hold = false, Dictionary<string, string>? environment = null) =>
        $"#!/bin/sh\ncd {Remote.Quote(folder)} || exit 1\nunset AGENT_TRAY_AGENT\nexport AGENT_TRAY_ID={Remote.Quote(id)}\n{string.Concat((environment ?? []).Select(v => $"export {v.Key}={Remote.Quote(v.Value)}\n"))}{string.Join(' ', args.Prepend(exe).Select(Remote.Quote))}\n"
        + (hold ? "code=$?\n[ $code -eq 0 ] || { printf '\\n[%s] Enter closes.\\n' \"$code\"; read -r _; }\nexit $code\n" : "exit $?\n");

    /// <summary>
    /// A program that a CLI started some time after itself and that still runs, or null. What starts along with it are its own helpers. A number of a process is
    /// used again later, so only one that is younger than its parent is its child.
    /// </summary>
    /// <param name="ready">When the CLI says that it began. One that stops at a question before that starts its helpers only after the answer.</param>
    internal static string? StartedLater(int pid, DateTime started, Dictionary<int, ProcInfo> all, Func<int, ProcDetails?> details, DateTime? ready = null)
    {
        bool Own(ProcInfo c, int parent) => c.Parent == parent && c.Pid != parent && !c.Exe.StartsWith("conhost", StringComparison.OrdinalIgnoreCase);
        var minute = TimeSpan.FromMinutes(1);
        // With a helper of the first minute it began as always, and what came later is work.
        var (from, until) = (started, started + minute);
        if (ready > until && !all.Values.Any(c => Own(c, pid) && details(c.Pid) is { } d && d.Started >= started && d.Started <= until)) (from, until) = (ready.Value.AddSeconds(-5), ready.Value + minute);
        var next = new Queue<(int Pid, DateTime Started)>([(pid, started)]);
        var seen = new HashSet<int> { pid };
        while (next.TryDequeue(out var p))
            foreach (var c in all.Values.Where(c => Own(c, p.Pid)))
            {
                if (!seen.Add(c.Pid)) continue;
                if (details(c.Pid) is not { } d) return c.Exe; // it cannot be told, so it counts
                if (d.Started < p.Started) continue;
                if (d.Started < from || d.Started > until) return c.Exe;
                next.Enqueue((c.Pid, d.Started));
            }
        return null;
    }

    public static IEnumerable<int> Ancestors(int pid, Dictionary<int, ProcInfo> all)
    {
        var seen = new HashSet<int>();
        while (all.TryGetValue(pid, out var p) && seen.Add(pid) && p.Parent != 0) yield return pid = p.Parent;
    }
}

public sealed class WindowsDesktop : Desktop
{
    private const string TerminalClass = "CASCADIA_HOSTING_WINDOW_CLASS", BrowserClass = "Chrome_WidgetWin_1", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public override Dictionary<int, ProcInfo> Processes() => Native.Processes();
    public override ProcDetails? Details(int pid) => Native.Details(pid);
    /// <summary>Rounded, because the two clocks drift a little.</summary>
    public override long BootTime() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Environment.TickCount64 / 1000;
    public override bool IsWindow(nint h) => Native.IsWindow(h);
    public override bool IsWindowVisible(nint h) => Native.IsWindowVisible(h);
    public override bool InFront(nint h) => Native.InFront() == h;
    public override void Show(nint h) => Native.Show(h);
    public override void Hide(nint h) => Native.Hide(h);
    public override void Close(nint h) => Native.Close(h);

    public override void OpenTerminal(Store store, string id, string title, string folder, string exe, List<string> args, Dictionary<string, string>? environment = null)
    {
        var terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (!File.Exists(terminal)) throw new InvalidOperationException("Windows Terminal is not installed.");
        var start = new ProcessStartInfo(terminal) { UseShellExecute = false };
        var line = args.All(Plain) && args.Sum(a => a.Length + 3) < 6000 ? CommandLine(id, exe, args, environment) : null;
        if (line is null)
        {
            // What cmd or Windows Terminal would change on the way goes in a file.
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("An argument has a character that is not allowed.");
            var file = store.PathOf("terminals", id + ".ps1");
            Store.WriteText(file, "\uFEFF" + Script(exe, args)); // without that mark, this PowerShell takes accents for something else
            line = CommandLine(id, Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file], environment);
        }
        foreach (var a in new[] { "-w", "-1", "new-tab", "--title", title, "--suppressApplicationTitle", "-d", folder, "cmd.exe", "/d", "/c", line })
            start.ArgumentList.Add(a);
        start.Environment.Remove("AGENT_TRAY_AGENT"); // it is a terminal, whoever started Agent Tray
        Process.Start(start)?.Dispose();
    }

    /// <summary>The line that cmd runs. It carries no free text: what cmd or Windows Terminal could take as a command is refused.</summary>
    internal static string CommandLine(string id, string exe, IEnumerable<string> args, Dictionary<string, string>? environment = null)
    {
        var parts = new List<string> { $"set AGENT_TRAY_ID={id}&&" };
        // These are written here, never by someone else.
        parts.AddRange((environment ?? []).Select(v => $"set {v.Key}={v.Value}&&"));
        parts.Add($"\"{exe}\"");
        foreach (var a in args.Prepend(exe))
            if (!Plain(a)) throw new InvalidOperationException("An argument has a character that is not allowed.");
        parts.AddRange(args.Select(a => a.Length == 0 || a.Contains(' ') ? Quoted(a) : a));
        return string.Join(' ', parts);
    }

    private static bool Plain(string a) => a.AsSpan().IndexOfAny("&|<>^%!\"\r\n;") < 0;
    /// <summary>A script (.cmd) reads its line again, so only a program takes everything.</summary>
    public override bool Fits(string exe, string argument) => Plain(argument) || exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>As programs of Windows read it: a quote, and the bars before one, take another bar.</summary>
    internal static string Quoted(string a) => "\"" + System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(a, @"(\\*)""", @"$1$1\"""), @"(\\+)$", "$1$1") + "\"";

    internal static string Script(string exe, List<string> args)
    {
        static string Text(string s) => "'" + System.Text.RegularExpressions.Regex.Replace(s, "['\u2018\u2019\u201A\u201B]", "$0$0") + "'"; // all of these end a text there
        return $"$s = New-Object Diagnostics.ProcessStartInfo {Text(exe)}, {Text(string.Join(' ', args.Select(Quoted)))}\r\n$s.UseShellExecute = $false\r\n$p = [Diagnostics.Process]::Start($s)\r\n$p.WaitForExit()\r\nexit $p.ExitCode\r\n";
    }

    /// <summary>A program can only be attached to one console, so another one of ours does it.</summary>
    private static Process Helper(string what, int pid, params string[] more) => Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "atray.exe"), [what, pid.ToString(), .. more])
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8 })!;

    public override bool Retry(nint window, int pid) => Did("retry", pid);

    public override bool Escape(nint window, int pid, string cli) => Did("escape", pid, cli);

    public override bool Trust(nint window, int pid) => Did("trust", pid);

    private static bool Did(string what, int pid, params string[] more)
    {
        using var p = Helper(what, pid, more);
        if (p.WaitForExit(10_000)) return p.ExitCode == 0;
        p.Kill();
        return false;
    }

    public override string Screen(nint window, int pid)
    {
        using var p = Helper("screen", pid);
        var text = p.StandardOutput.ReadToEndAsync();
        if (p.WaitForExit(10_000)) return p.ExitCode == 0 ? text.Result : "";
        p.Kill();
        return "";
    }

    /// <summary>One helper goes from console to console. The ones it did not get to, because one of them held it, are read one by one.</summary>
    public override Dictionary<int, string> Screens(List<(nint Window, int Pid)> all)
    {
        if (all.Count < 2) return base.Screens(all);
        using var p = Helper("screens", all[0].Pid, [.. all.Skip(1).Select(x => x.Pid.ToString())]);
        var text = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) p.Kill();
        var read = ScreenState.Several(text.Result);
        foreach (var (window, pid) in all.Where(x => !read.ContainsKey(x.Pid))) read[pid] = Screen(window, pid);
        return read;
    }

    public override (int Column, string Above, string Line)? Caret(nint window, int pid)
    {
        using var p = Helper("caret", pid);
        var text = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) { p.Kill(); return null; }
        return p.ExitCode == 0 && text.Result.Split('\n') is [var column, var above, var line, ..] && int.TryParse(column, out var x) ? (x, above, line) : null;
    }

    public override bool Answer(nint window, int pid, string print, bool yes) => Pressed(pid, print, yes ? "yes" : "no");
    public override bool AnswerAlways(nint window, int pid, string print, int which) => Pressed(pid, print, $"always{which}");

    public override Filled Fill(nint window, int pid, string print, string value, string cli)
    {
        using var p = Helper("fill", pid, print, cli);
        p.StandardInput.Write(value);
        p.StandardInput.Close();
        if (p.WaitForExit(30_000)) return p.ExitCode switch { 0 => Filled.Yes, 3 => Filled.Left, _ => Filled.No };
        p.Kill();
        return Filled.Left;
    }

    public override bool Choose(nint window, int pid, string print, int option, string cli = "claude") => Pressed(pid, print, option.ToString(), cli);

    private static bool Pressed(int pid, string print, string what, string cli = "claude")
    {
        using var p = Helper("answer", pid, print, what, cli);
        if (p.WaitForExit(20_000)) return p.ExitCode == 0;
        p.Kill();
        return false;
    }

    public override void Type(nint window, int pid, string line)
    {
        using var p = Helper("type", pid);
        p.StandardInput.Write(line);
        p.StandardInput.Close();
        if (!p.WaitForExit(30_000)) { p.Kill(); throw new InvalidOperationException("The terminal did not take the text."); }
        if (p.ExitCode != 0) throw new InvalidOperationException("The text could not be typed in the terminal.");
    }

    public override Slipped Slip(nint window, int pid, string cli, string line)
    {
        using var p = Helper("slip", pid, cli);
        p.StandardInput.Write(line);
        p.StandardInput.Close();
        if (!p.WaitForExit(30_000)) { p.Kill(); return Slipped.Left; }
        return p.ExitCode switch { 0 => Slipped.Sent, 3 => Slipped.NotNow, _ => Slipped.Left };
    }

    public override nint FindTerminal(string mark) => Native.Windows(TerminalClass).FirstOrDefault(x => x.Title.EndsWith(mark))?.Handle ?? 0;

    /// <summary>Windows does not say in which tab it is.</summary>
    public override nint HostOf(int pid)
    {
        // One process has every window of Windows Terminal; only the console of the program knows in which one it is.
        using var p = Helper("window", pid);
        var text = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(5000)) { p.Kill(); return 0; }
        return nint.TryParse(text.Result.Trim(), out var h) && Native.Windows(TerminalClass).Any(w => w.Handle == h) ? h : 0;
    }

    public override string? FindBrowser()
    {
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
        return new[] { @"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" }.SelectMany(t => roots.Select(r => Path.Combine(r, t))).FirstOrDefault(File.Exists);
    }

    private IEnumerable<Native.Window> BrowserWindows(string profileArgument) => Native.Windows(BrowserClass).Where(w => w.Title.Length > 0 && Details(w.Pid)?.Args.Contains(profileArgument, StringComparer.OrdinalIgnoreCase) == true);
    public override nint BrowserWindow(string profileArgument) => BrowserWindows(profileArgument).FirstOrDefault()?.Handle ?? 0;
    public override void CloseBrowser(string profileArgument) { foreach (var w in BrowserWindows(profileArgument).ToList()) Native.Close(w.Handle); }
    public override (string Titles, bool InFront) BrowserUse(string profileArgument)
    {
        var all = BrowserWindows(profileArgument).ToList();
        return (string.Join('\n', all.Select(w => w.Title).Order()), all.Any(w => w.Handle == Native.InFront()));
    }

    public override bool StartsWithComputer
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("AgentTray") is not null;
        }
        set
        {
            if (!OperatingSystem.IsWindows()) return;
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("AgentTray", $"\"{Path.Combine(AppContext.BaseDirectory, "AgentTray.exe")}\" --quiet"); else k.DeleteValue("AgentTray", false);
        }
    }
}
