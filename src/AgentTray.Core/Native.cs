using System.Runtime.InteropServices;
using System.Text;

namespace AgentTray.Core;

public sealed record ProcInfo(int Pid, int Parent, string Exe);

/// <summary>What a process was started with, read from its own memory (same user only).</summary>
public sealed record ProcDetails(List<string> Args, string Folder, string? TrayId, DateTime Started);

/// <summary>The few Windows calls the resident needs. No WMI: it costs a process and tens of megabytes.</summary>
public static partial class Native
{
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
            string? id = null;
            if (ReadProcessMemory(h, parameters + 0x80, &environment, sizeof(nint), out _) && ReadProcessMemory(h, parameters + 0x3F0, &size, sizeof(nint), out _) && size is > 0 and < 1_000_000)
                id = Block(environment, size).Split('\0').FirstOrDefault(v => v.StartsWith("AGENT_TRAY_ID=", StringComparison.OrdinalIgnoreCase))?[14..].Trim();
            GetProcessTimes(h, out var created, out _, out _, out _);
            return new(Split(line), folder, id, DateTime.FromFileTimeUtc(created));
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
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindow(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint h, int how);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint h);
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

    /// <summary>When the computer started, in Unix seconds. Rounded, because the two clocks drift a little.</summary>
    public static long BootTime() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Environment.TickCount64 / 1000;
}
