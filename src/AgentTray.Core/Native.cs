using System.Runtime.InteropServices;
using System.Text;

namespace AgentTray.Core;

/// <summary>The few Windows calls the resident needs. No WMI: it costs a process and tens of megabytes.</summary>
public static partial class Native
{
    // ---------------------------------------------------------------- a console seen from elsewhere

    [StructLayout(LayoutKind.Sequential)] private struct Cell { public char Char; public ushort Look; }
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool ReadConsoleOutputW(nint h, Cell* cells, int size, int from, short* part);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetConsoleCursorInfo(nint h, int* info);

    /// <summary>Writes what the console of a program shows, each time it changes, and types there what it reads. It lasts as long as the program, or as who asked for it.</summary>
    public static unsafe void Mirror(int pid, Stream from, Stream to)
    {
        if (Attach(pid) is not var (input, output)) return;
        new Thread(() =>
        {
            var buffer = new byte[4096];
            var keys = new TerminalKeys();
            try { while (from.Read(buffer) is var n and > 0) foreach (var k in keys.Read(buffer.AsSpan(0, n))) Press(input, k.Char, k.Key, k.State); } catch (IOException) { }
            Environment.Exit(0);
        }) { IsBackground = true }.Start();
        Cell[] before = [];
        var (width, height, cursor) = (0, 0, "");
        var info = stackalloc short[11];
        var seen = stackalloc int[2];
        var part = stackalloc short[4];
        while (GetConsoleScreenBufferInfo(output, info))
        {
            int w = info[7] - info[5] + 1, h = info[8] - info[6] + 1;
            var text = new StringBuilder();
            if ((w, h) != (width, height)) { (width, height, before) = (w, h, new Cell[w * h]); text.Append($"\e[8;{h};{w}t\e[0m\e[2J"); }
            var now = new Cell[w * h];
            var good = true;
            // A few lines at a time: the console does not give much at once.
            for (var y = 0; y < h && good; y += 20)
            {
                var some = Math.Min(20, h - y);
                (part[0], part[1], part[2], part[3]) = (info[5], (short)(info[6] + y), info[7], (short)(info[6] + y + some - 1));
                fixed (Cell* c = &now[y * w]) good = ReadConsoleOutputW(output, c, w | some << 16, 0, part);
            }
            if (!good) { Thread.Sleep(50); continue; }
            for (var y = 0; y < h; y++)
            {
                var line = now.AsSpan(y * w, w);
                if (MemoryMarshal.AsBytes(line).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan(y * w, w)))) continue;
                text.Append($"\e[{y + 1};1H");
                var look = -1;
                foreach (var c in line)
                {
                    if ((c.Look & 0x200) != 0) continue; // the other half of a wide one
                    if ((c.Look & 0x40FF) != look) text.Append(Look(look = c.Look & 0x40FF));
                    text.Append(c.Char < ' ' ? ' ' : c.Char);
                }
                text.Append("\e[0m\e[K");
            }
            before = now;
            var shown = GetConsoleCursorInfo(output, seen) && seen[1] != 0;
            var at = $"\e[{info[3] - info[6] + 1};{info[2] - info[5] + 1}H\e[?25{(shown ? 'h' : 'l')}";
            if (text.Length > 0 || at != cursor) { text.Append(cursor = at); to.Write(Encoding.UTF8.GetBytes(text.ToString())); to.Flush(); }
            Thread.Sleep(60);
        }
    }

    private static string Look(int l)
    {
        static int Color(int c) => (c & 1) << 2 | c & 2 | (c & 4) >> 2; // blue and red are the other way around here
        int ink = l & 15, paper = l >> 4 & 15;
        return $"\e[0{((l & 0x4000) != 0 ? ";7" : "")}{(ink == 7 ? "" : $";{(ink > 7 ? 90 : 30) + Color(ink)}")}{(paper == 0 ? "" : $";{(paper > 7 ? 100 : 40) + Color(paper)}")}m";
    }

    // ---------------------------------------------------------------- processes

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public fixed char Exe[260];
    }

    [LibraryImport("kernel32")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [LibraryImport("kernel32", EntryPoint = "Process32FirstW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool Process32First(nint h, ref ProcessEntry e);
    [LibraryImport("kernel32", EntryPoint = "Process32NextW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool Process32Next(nint h, ref ProcessEntry e);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool ReadProcessMemory(nint h, nint address, void* buffer, nint size, out nint read);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessTimes(nint h, out long created, out long exited, out long kernel, out long user);
    [LibraryImport("ntdll")] private static unsafe partial int NtQueryInformationProcess(nint h, int kind, void* info, int size, out int written);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] private static unsafe partial char** CommandLineToArgvW(string line, out int count);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint p);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeConsole();
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachConsole(int pid);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNumberOfConsoleInputEvents(nint h, out int count);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool WriteConsoleInputW(nint h, KeyRecord* keys, int count, out int written);

    [LibraryImport("kernel32")] private static partial nint GetConsoleWindow();
    [LibraryImport("user32")] private static partial nint GetAncestor(nint h, uint what);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetConsoleScreenBufferInfo(nint h, short* info);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool ReadConsoleOutputCharacterW(nint h, char* text, int length, uint from, out int read);

    /// <summary>The window that shows the console of another program, or 0. This program leaves its own console for good.</summary>
    public static nint WindowOfConsole(int pid)
    {
        FreeConsole();
        return AttachConsole(pid) ? GetAncestor(GetConsoleWindow(), 3) : 0;
    }

    /// <summary>Answers yes to the question about trusting the folder, if that is what the console of the program shows.</summary>
    public static bool Trust(int pid) => Attach(pid) is var (input, output) && TrustQuestion.Answer(() => Screen(output), down => Arrow(input, down), () => Press(input, '\r', 13), () => Press(input, 'y', 'Y'));

    /// <summary>Presses R only while Codex offers to try again, and says whether it was so.</summary>
    public static bool Retry(int pid) => Attach(pid) is var (input, output) && ScreenState.HeldElsewhere(Screen(output)) && Press(input, 'r', 'R');

    /// <summary>Ends the turn of the CLI in the console of the program.</summary>
    public static bool Escape(int pid, string cli) => Attach(pid) is var (input, output) && ScreenState.Stop(cli, () => Screen(output),
        () => Caret(output)?.Split('\n') is [var column, var above, var at] ? (int.Parse(column), above, at) : null, () => Press(input, '\x1b', 27));

    /// <summary>What the console of the program shows, or null.</summary>
    public static string? Screen(int pid) => Attach(pid) is var (_, output) ? Screen(output) : null;

    /// <summary>The column of the cursor, the line above it and its own, one in each line. Null when the console cannot be read.</summary>
    public static string? Caret(int pid)
    {
        return Attach(pid) is var (_, output) ? Caret(output) : null;
    }

    private static unsafe string? Caret(nint output)
    {
        var info = stackalloc short[11];
        if (!GetConsoleScreenBufferInfo(output, info) || info[0] <= 0) return null;
        var width = info[0];
        string Line(int y)
        {
            var line = new char[width];
            fixed (char* c = line) return y >= 0 && ReadConsoleOutputCharacterW(output, c, width, (uint)(ushort)y << 16, out var n) ? new(line, 0, n) : "";
        }
        return $"{info[2]}\n{Line(info[3] - 1)}\n{Line(info[3])}";
    }

    /// <summary>Answers the question with this print, if it is the one on the console of the program.</summary>
    public static bool Answer(int pid, string print, bool yes) =>
        Attach(pid) is var (input, output) && ScreenQuestion.Answer(() => Screen(output), down => Arrow(input, down), () => Press(input, '\r', 13), print, yes);

    public static bool AnswerAlways(int pid, string print, int which) =>
        Attach(pid) is var (input, output) && ScreenQuestion.AnswerAlways(() => Screen(output), down => Arrow(input, down), () => Press(input, '\r', 13), print, which);

    /// <summary>Types a password, if that is what the program with this console still waits for.</summary>
    internal static Filled Fill(int pid, string print, string cli, string value) =>
        Attach(pid) is not var (input, output) ? Filled.No : SecretField.Fill(cli, () => Screen(output), () => Caret(output)?.Split('\n') is [var column, var above, var at] ? (int.Parse(column), above, at) : null,
            text => text.All(c => Press(input, c, 0)), () => Press(input, '\r', 13), print, value);

    /// <summary>The same for a question with a list: an option from 1, or 0 to leave it.</summary>
    public static bool Choose(int pid, string print, int option, string cli = "claude") =>
        Attach(pid) is var (input, output) && ScreenChoice.Answer(() => Screen(output), down => Arrow(input, down), () => Press(input, '\r', 13), () => Press(input, '\x1b', 27), print, option, cli: cli,
            key: k => _ = k switch
            {
                "Enter" => Press(input, '\r', 13), "Space" => Press(input, ' ', 32), "Esc" => Press(input, '\x1b', 27), "Tab" => Press(input, '\t', 9),
                "Up" => Press(input, '\0', 38), "Down" => Press(input, '\0', 40), "Left" => Press(input, '\0', 37), "Right" => Press(input, '\0', 39),
                "C-f" => Press(input, '\x06', 'F', 8),
                [var c] => Press(input, c, char.ToUpperInvariant(c), char.IsAsciiLetterUpper(c) ? 16u : 0),
                _ => false,
            });

    /// <summary>Types in a CLI that is in the middle of a turn, if that is safe.</summary>
    public static Slipped Slip(int pid, string cli, string line)
    {
        if (Attach(pid) is not var (input, output)) return Slipped.NotNow;
        return MidTurn.Say(cli, line, () => Screen(output), () => Caret(output)?.Split('\n') is [var column, var above, var at] ? (int.Parse(column), above, at) : null,
            text => { for (var i = 0; i < text.Length; i++) { Press(input, text[i], 0); if (i % 64 == 63) Thread.Sleep(10); } }, () => Press(input, '\r', 13));
    }

    /// <summary>The console of another program. This program leaves its own for good.</summary>
    private static (nint Input, nint Output)? Attach(int pid)
    {
        FreeConsole();
        if (!AttachConsole(pid)) return null;
        nint input = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0), output = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
        return input == -1 || output == -1 ? null : (input, output);
    }

    private static void Arrow(nint input, bool down) => Press(input, '\0', (ushort)(down ? 40 : 38));

    private static unsafe string Screen(nint output)
    {
        var info = stackalloc short[11]; // size, cursor, attributes, visible part (left, top, right, bottom), largest
        if (!GetConsoleScreenBufferInfo(output, info)) return "";
        var text = new System.Text.StringBuilder();
        var line = new char[Math.Max((int)info[0], 1)];
        for (var y = info[6]; y <= info[8]; y++)
            fixed (char* c = line)
                if (ReadConsoleOutputCharacterW(output, c, line.Length, (uint)(ushort)y << 16, out var n)) text.Append(c, n).Append('\n');
        return text.ToString();
    }

    private static unsafe bool Press(nint input, char c, ushort key, uint state = 0)
    {
        var keys = stackalloc KeyRecord[2];
        keys[0] = new() { Type = 1, Down = 1, Repeat = 1, Key = key, Char = c, State = state };
        keys[1] = keys[0] with { Down = 0 };
        return WriteConsoleInputW(input, keys, 2, out var n) && n == 2;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct KeyRecord
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort Key;
        [FieldOffset(14)] public ushort Char;
        [FieldOffset(16)] public uint State;
    }

    /// <summary>Types in the console of another program. This program leaves its own console for good.</summary>
    public static unsafe bool Type(int pid, string line)
    {
        FreeConsole();
        if (!AttachConsole(pid)) return false;
        var h = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0);
        if (h == -1) return false;
        for (var i = 0; i < line.Length; i++)
        {
            if (!Press(h, line[i], 0)) return false;
            if (i % 64 == 63) Thread.Sleep(10);
        }
        // An Enter that comes along with the text would be part of it, so the program has to be done with the rest first.
        for (var i = 0; i < 200 && GetNumberOfConsoleInputEvents(h, out var left) && left > 0; i++) Thread.Sleep(50);
        Thread.Sleep(500 + Math.Min(line.Length / 4, 2000));
        return Press(h, '\r', 13);
    }

    public static unsafe Dictionary<int, ProcInfo> Processes()
    {
        var r = new Dictionary<int, ProcInfo>(512);
        var h = CreateToolhelp32Snapshot(2, 0);
        if (h == -1) return r;
        try
        {
            var e = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (var ok = Process32First(h, ref e); ok; ok = Process32Next(h, ref e))
                r[(int)e.Pid] = new((int)e.Pid, (int)e.Parent, new string(e.Exe));
        }
        finally { CloseHandle(h); }
        return r;
    }

    /// <summary>Command line, folder and the AGENT_TRAY_ID variable of a 64-bit process of this user; null if it cannot be read.</summary>
    public static unsafe ProcDetails? Details(int pid)
    {
        var h = OpenProcess(0x0410, false, pid); // QUERY_INFORMATION | VM_READ
        if (h == 0) return null;
        try
        {
            var basic = stackalloc nint[6];
            if (NtQueryInformationProcess(h, 0, basic, 6 * sizeof(nint), out _) != 0 || basic[1] == 0) return null;
            nint read;
            if (!ReadProcessMemory(h, basic[1] + 0x20, &read, sizeof(nint), out _)) return null;
            var parameters = read;
            string Text(int offset)
            {
                ushort length; nint at;
                if (!ReadProcessMemory(h, parameters + offset, &length, 2, out _) || !ReadProcessMemory(h, parameters + offset + 8, &at, sizeof(nint), out _)) return "";
                return Block(at, length);
            }
            string Block(nint at, nint bytes)
            {
                if (at == 0 || bytes <= 0) return "";
                var chars = new char[bytes / 2];
                fixed (char* p = chars)
                    return ReadProcessMemory(h, at, p, bytes, out _) ? new string(chars) : "";
            }
            var folder = Text(0x38).TrimEnd('\\');
            if (folder.EndsWith(':')) folder += "\\";
            var line = Text(0x70);
            if (line.Length == 0) return null;
            nint environment, size;
            string? id = null, config = null, codex = null;
            if (ReadProcessMemory(h, parameters + 0x80, &environment, sizeof(nint), out _) && ReadProcessMemory(h, parameters + 0x3F0, &size, sizeof(nint), out _) && size is > 0 and < 1_000_000)
                foreach (var v in Block(environment, size).Split('\0'))
                    if (v.StartsWith("AGENT_TRAY_ID=", StringComparison.OrdinalIgnoreCase)) id = v[14..].Trim();
                    else if (v.StartsWith("CLAUDE_CONFIG_DIR=", StringComparison.OrdinalIgnoreCase)) config = v[18..];
                    else if (v.StartsWith("CODEX_HOME=", StringComparison.OrdinalIgnoreCase)) codex = v[11..];
            GetProcessTimes(h, out var created, out _, out _, out _);
            return new(Split(line), folder, id, DateTime.FromFileTimeUtc(created), config, codex);
        }
        finally { CloseHandle(h); }
    }

    private static unsafe List<string> Split(string line)
    {
        var p = CommandLineToArgvW(line, out var n);
        if (p is null) return [line];
        var r = new List<string>(n);
        for (var i = 0; i < n; i++) r.Add(new string(p[i]));
        LocalFree((nint)p);
        return r;
    }

    // ---------------------------------------------------------------- windows

    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool EnumWindows(delegate* unmanaged<nint, nint, int> f, nint p);
    [LibraryImport("user32", EntryPoint = "GetClassNameW")] private static unsafe partial int GetClassName(nint h, char* s, int n);
    [LibraryImport("user32", EntryPoint = "GetWindowTextW")] private static unsafe partial int GetWindowText(nint h, char* s, int n);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint h, out int pid);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetNamedPipeClientProcessId(nint pipe, out uint pid);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindow(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint h, int how);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint h);
    [LibraryImport("user32", EntryPoint = "GetForegroundWindow")] internal static partial nint InFront();
    [LibraryImport("user32", EntryPoint = "PostMessageW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessage(nint h, uint m, nint w, nint l);

    public sealed record Window(nint Handle, int Pid, string Class, string Title);

    [ThreadStatic] private static List<Window>? _found;

    public static unsafe List<Window> Windows(string className)
    {
        _found = [];
        EnumWindows(&Collect, 0);
        var r = _found;
        _found = null;
        return r.Where(w => w.Class == className).ToList();
    }

    [UnmanagedCallersOnly]
    private static unsafe int Collect(nint h, nint _)
    {
        var s = stackalloc char[256];
        var cls = new string(s, 0, GetClassName(h, s, 256));
        if (cls is not ("CASCADIA_HOSTING_WINDOW_CLASS" or "Chrome_WidgetWin_1")) return 1;
        var title = new string(s, 0, GetWindowText(h, s, 256));
        GetWindowThreadProcessId(h, out var pid);
        _found!.Add(new(h, pid, cls, title));
        return 1;
    }

    public static void Hide(nint h) => ShowWindow(h, 0);

    public static void Show(nint h)
    {
        ShowWindow(h, IsIconic(h) ? 9 : 5);
        SetForegroundWindow(h);
    }

    /// <summary>Asks the window to close, as the X button does.</summary>
    public static void Close(nint h) => PostMessage(h, 0x0010, 0, 0);
}
