using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace AgentTray.Core;

/// <summary>A program in a terminal of its own, on Linux, so that someone who is not in front of this computer sees it. It is not started by a fork, which .NET does not survive.</summary>
[SupportedOSPlatform("linux")]
public sealed partial class Pty : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Size { public ushort Rows, Columns, Width, Height; }

    [LibraryImport("libc", SetLastError = true)] private static partial int posix_openpt(int flags);
    [LibraryImport("libc", SetLastError = true)] private static partial int grantpt(int fd);
    [LibraryImport("libc", SetLastError = true)] private static partial int unlockpt(int fd);
    [LibraryImport("libc", SetLastError = true)] private static unsafe partial int ptsname_r(int fd, byte* name, nint length);
    [LibraryImport("libc", SetLastError = true)] private static partial int ioctl(int fd, nuint request, ref Size size);
    [LibraryImport("libc")] private static unsafe partial int posix_spawn_file_actions_init(void* a);
    [LibraryImport("libc")] private static unsafe partial int posix_spawn_file_actions_destroy(void* a);
    [LibraryImport("libc")] private static unsafe partial int posix_spawn_file_actions_addopen(void* a, int fd, byte* path, int flags, uint mode);
    [LibraryImport("libc")] private static unsafe partial int posix_spawn_file_actions_adddup2(void* a, int from, int to);
    [LibraryImport("libc")] private static unsafe partial int posix_spawnattr_init(void* a);
    [LibraryImport("libc")] private static unsafe partial int posix_spawnattr_destroy(void* a);
    [LibraryImport("libc")] private static unsafe partial int posix_spawnattr_setflags(void* a, short flags);
    [LibraryImport("libc")] private static unsafe partial int posix_spawnattr_setsigdefault(void* a, void* set);
    [LibraryImport("libc")] private static unsafe partial int posix_spawnattr_setsigmask(void* a, void* set);
    [LibraryImport("libc")] private static unsafe partial int sigemptyset(void* set);
    [LibraryImport("libc")] private static unsafe partial int sigfillset(void* set);
    [LibraryImport("libc")] private static unsafe partial int posix_spawn(out int pid, byte* path, void* actions, void* attributes, byte** argv, byte** envp);
    [LibraryImport("libc")] private static unsafe partial int waitpid(int pid, int* status, int options);
    [LibraryImport("libc")] private static partial int kill(int pid, int signal);

    private const int ReadWrite = 2, NotMine = 0x100, CloseOnExec = 0x80000;
    private const short SetSession = 0x80, SetDefaults = 0x04, SetMask = 0x08;

    private readonly SafeFileHandle _handle;
    private readonly int _fd, _pid;
    private int _over;
    public FileStream Stream { get; }

    private Pty(int fd, int pid)
    {
        (_fd, _pid) = (fd, pid);
        _handle = new(fd, true);
        Stream = new(_handle, FileAccess.ReadWrite, 0, false);
    }

    private static void Good(bool ok, string what) { if (!ok) throw new InvalidOperationException($"{what}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}"); }

    public static unsafe Pty Open(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, int columns, int rows)
    {
        var fd = posix_openpt(ReadWrite | NotMine | CloseOnExec);
        Good(fd >= 0, "terminal");
        var texts = new List<nint>();
        byte* Text(string s) { var p = Marshal.StringToCoTaskMemUTF8(s); texts.Add(p); return (byte*)p; }
        byte** List(IEnumerable<string> all)
        {
            var l = all.ToList();
            var p = (byte**)Marshal.AllocCoTaskMem((l.Count + 1) * sizeof(nint));
            texts.Add((nint)p);
            for (var i = 0; i < l.Count; i++) p[i] = Text(l[i]);
            p[l.Count] = null;
            return p;
        }
        // Larger than what any C library keeps there.
        byte* actions = stackalloc byte[512], attributes = stackalloc byte[1024], every = stackalloc byte[256], none = stackalloc byte[256], name = stackalloc byte[128];
        try
        {
            Good(grantpt(fd) == 0 && unlockpt(fd) == 0, "terminal");
            if (ptsname_r(fd, name, 128) != 0) throw new InvalidOperationException("The terminal has no name.");
            var size = new Size { Rows = (ushort)rows, Columns = (ushort)columns };
            _ = ioctl(fd, 0x5414, ref size);
            _ = posix_spawn_file_actions_init(actions);
            _ = posix_spawnattr_init(attributes);
            // It begins a session, and the first terminal that it opens becomes its own.
            _ = posix_spawn_file_actions_addopen(actions, 0, name, ReadWrite, 0);
            _ = posix_spawn_file_actions_adddup2(actions, 0, 1);
            _ = posix_spawn_file_actions_adddup2(actions, 0, 2);
            _ = sigfillset(every);
            _ = sigemptyset(none);
            _ = posix_spawnattr_setsigdefault(attributes, every);
            _ = posix_spawnattr_setsigmask(attributes, none);
            _ = posix_spawnattr_setflags(attributes, SetSession | SetDefaults | SetMask);
            var error = posix_spawn(out var pid, Text(exe), actions, attributes, List(args.Prepend(exe)), List(environment.Select(v => $"{v.Key}={v.Value}")));
            _ = posix_spawn_file_actions_destroy(actions);
            _ = posix_spawnattr_destroy(attributes);
            if (error != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)}: {new Win32Exception(error).Message}");
            var r = new Pty(fd, pid);
            fd = -1;
            return r;
        }
        finally
        {
            foreach (var p in texts) Marshal.FreeCoTaskMem(p);
            if (fd >= 0) new SafeFileHandle(fd, true).Dispose();
        }
    }

    public void Resize(int columns, int rows)
    {
        var size = new Size { Rows = (ushort)Math.Clamp(rows, 2, 500), Columns = (ushort)Math.Clamp(columns, 2, 1000) };
        if (Volatile.Read(ref _over) == 0) _ = ioctl(_fd, 0x5414, ref size);
    }

    /// <summary>Ends only the program that was started here: with tmux, that is the view and not the terminal.</summary>
    public unsafe void Dispose()
    {
        if (Interlocked.Exchange(ref _over, 1) == 1) return;
        _ = kill(_pid, 1);
        for (var i = 0; i < 50; i++) { if (waitpid(_pid, null, 1) != 0) break; if (i == 40) _ = kill(_pid, 9); Thread.Sleep(20); }
        Stream.Dispose();
    }
}
