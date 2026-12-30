using System.Runtime.InteropServices;
using AgentTray.Core;

namespace AgentTray;

/// <summary>The icon next to the clock and its menu, straight on Win32: no UI framework stays in memory.</summary>
internal static unsafe partial class Tray
{
    private const uint Callback = 0x8001, Update = 0x8002;
    private static nint _window;
    private static uint _taskbarCreated;
    private static Hub _hub = null!;
    private static nint _icon, _iconBusy, _iconAlert;
    private static string _status = "";

    [StructLayout(LayoutKind.Sequential)]
    private struct WndClass
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Proc;
        public int ClsExtra, WndExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* MenuName, ClassName;
        public nint IconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public Point At; public uint Private; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Hwnd;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [LibraryImport("user32", EntryPoint = "RegisterClassExW")] private static partial ushort RegisterClassEx(in WndClass c);
    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint p);
    [LibraryImport("user32", EntryPoint = "DefWindowProcW")] private static partial nint DefWindowProc(nint h, uint m, nint w, nint l);
    [LibraryImport("user32", EntryPoint = "GetMessageW")] private static partial int GetMessage(out Msg m, nint h, uint a, uint b);
    [LibraryImport("user32", EntryPoint = "DispatchMessageW")] private static partial nint DispatchMessage(in Msg m);
    [LibraryImport("user32", EntryPoint = "PostMessageW")] private static partial int PostMessage(nint h, uint m, nint w, nint l);
    [LibraryImport("user32")] private static partial void PostQuitMessage(int code);
    [LibraryImport("user32", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string s);
    [LibraryImport("shell32", EntryPoint = "Shell_NotifyIconW")] private static partial int NotifyIcon(uint m, in IconData d);
    [LibraryImport("user32")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)] private static partial int AppendMenu(nint m, uint flags, nint id, string? text);
    [LibraryImport("user32")] private static partial int DestroyMenu(nint m);
    [LibraryImport("user32")] private static partial int TrackPopupMenuEx(nint m, uint flags, int x, int y, nint h, nint p);
    [LibraryImport("user32")] private static partial int GetCursorPos(out Point p);
    [LibraryImport("user32")] private static partial int SetForegroundWindow(nint h);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(string? n);
    [LibraryImport("user32", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadImage(nint i, string name, uint type, int x, int y, uint flags);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int i);
    [LibraryImport("uxtheme", EntryPoint = "#135")] private static partial int SetPreferredAppMode(int mode);

    public static void Run(Hub hub)
    {
        _hub = hub;
        try { SetPreferredAppMode(1); } catch (EntryPointNotFoundException) { /* light menu on an old Windows */ }
        var instance = GetModuleHandle(null);
        fixed (char* name = "AgentTrayWindow")
        {
            RegisterClassEx(new WndClass { Size = (uint)sizeof(WndClass), Proc = &Proc, Instance = instance, ClassName = name });
            // A normal window, never shown: a message-only one would not hear that Explorer restarted or that Windows is shutting down.
            _window = CreateWindowEx(0, "AgentTrayWindow", "Agent Tray", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        }
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        var size = GetSystemMetrics(49);
        nint Load(string n) => LoadImage(0, Path.Combine(AppContext.BaseDirectory, "assets", n), 1, size, size, 0x10);
        (_icon, _iconBusy, _iconAlert) = (Load("agent-tray.ico"), Load("agent-tray-busy.ico"), Load("agent-tray-alert.ico"));
        Put(0);
        hub.Changed += () => PostMessage(_window, Update, 0, 0);
        while (GetMessage(out var m, 0, 0, 0) > 0) DispatchMessage(m);
        Put(2);
    }

    public static void Quit() => PostMessage(_window, 0x0010, 0, 0);

    [UnmanagedCallersOnly]
    private static nint Proc(nint h, uint m, nint w, nint l)
    {
        try
        {
            if (m == _taskbarCreated && m != 0) { Put(0); return 0; }
            switch (m)
            {
                case Callback:
                    if ((l & 0xFFFF) is 0x0202 or 0x0400) TrayMenu.OpenWindow(); // left click, or Enter on the keyboard
                    else if ((l & 0xFFFF) is 0x007B) Menu();
                    return 0;
                case Update: Put(1); return 0;
                case 0x0011: _hub.Closing(); return 1; // WM_QUERYENDSESSION
                case 0x0016: if (w == 0) _hub.KeepRunning(); return 0; // WM_ENDSESSION, cancelled by another program
                case 0x0010: PostQuitMessage(0); return 0;
            }
        }
        catch (Exception e) { Program.Store.Log($"tray: {e}"); }
        return DefWindowProc(h, m, w, l);
    }

    /// <summary>0 adds, 1 updates and 2 removes.</summary>
    private static void Put(uint what)
    {
        var d = new IconData { Size = (uint)sizeof(IconData), Hwnd = _window, Id = 1, Flags = 1 | 2 | 4 | 0x80, Callback = Callback, Version = 4 };
        if (what != 2)
        {
            var (tip, busy, alert) = TrayMenu.Summary(_hub.View());
            var now = $"{tip}|{busy}|{alert}";
            if (what == 1 && now == _status) return;
            _status = now;
            d.Icon = alert ? _iconAlert : busy ? _iconBusy : _icon;
            tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(new Span<char>(d.Tip, 127));
        }
        NotifyIcon(what, d);
        if (what == 0) NotifyIcon(4, d);
    }

    private static void Menu()
    {
        _hub.Look();
        var actions = new List<Request?>();
        nint Fill(List<MenuEntry> entries)
        {
            var m = CreatePopupMenu();
            foreach (var e in entries)
            {
                var text = (e.Right.Length > 0 ? $"{e.Text}\t{e.Right}" : e.Text).Replace("&", "&&");
                if (e.Text.Length == 0) AppendMenu(m, 0x800, 0, null);
                else if (e.Children is { } c) AppendMenu(m, 0x10, Fill(c), text);
                else { actions.Add(e.Request); AppendMenu(m, (e.Checked ? 8u : 0) | (e.Enabled ? 0u : 1), actions.Count, text); }
            }
            return m;
        }
        var root = Fill(TrayMenu.Build(_hub.View()));
        GetCursorPos(out var at);
        SetForegroundWindow(_window); // otherwise the menu does not close on a click outside
        var chosen = TrackPopupMenuEx(root, 0x100 | 0x2 | 0x20, at.X, at.Y, _window, 0);
        DestroyMenu(root); // with its submenus
        if (chosen <= 0 || actions[chosen - 1] is not { } r) return;
        if (r.Command == "quit") Quit();
        else if (r.Command == TrayMenu.Window) TrayMenu.OpenWindow(r.Text);
        else Program.Act(_hub, r);
    }

    public static void Balloon(string text)
    {
        var d = new IconData { Size = (uint)sizeof(IconData), Hwnd = _window, Id = 1, Flags = 0x10, InfoFlags = 1 };
        text.AsSpan(0, Math.Min(text.Length, 255)).CopyTo(new Span<char>(d.Info, 255));
        "Agent Tray".AsSpan().CopyTo(new Span<char>(d.InfoTitle, 63));
        NotifyIcon(1, d);
    }
}
