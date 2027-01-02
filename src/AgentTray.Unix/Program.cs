using System.Diagnostics;
using System.Runtime.InteropServices;
using AgentTray.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AgentTray;

/// <summary>The resident on macOS and Linux. On a computer without a screen it runs the same, without the icon.</summary>
internal static class Program
{
    private static readonly TaskCompletionSource Ended = new();
    private static Action _quit = () => Ended.TrySetResult();

    [STAThread]
    private static int Main(string[] args)
    {
        Inherited.Clean();
        var store = new Store();
        // One per user and per data folder. The system lets go of the file however the program ends.
        FileStream only;
        try { only = new(store.PathOf("running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            if (!args.Contains("--quiet")) TrayMenu.OpenWindow();
            return 0;
        }
        using var mine = only;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => store.Log($"fatal: {e.ExceptionObject}");
        Programs.UseShellPath();
        using var end = new CancellationTokenSource();
        using var hub = new Hub(store);
        Texts.Use(hub.Settings.Language);
        // The computer is going off: what is open now is what comes back.
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; hub.Closing(); _quit(); });
        using var hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = true); // started from a terminal that closed
        hub.QuitAsked += () => _quit();
        hub.Start();
        _ = Task.Run(() => { try { Skill.Refresh(); } catch (Exception e) { store.Log($"skill: {e.Message}"); } }); // who installed it gets the one of this version
        _ = Task.Run(() => Channel.Serve(hub, store, end.Token));
        store.Log("started");
        if (Desktop.Current.HasScreen && !args.Contains("--no-icon"))
            AppBuilder.Configure(() => new TrayApp(hub, store, q => _quit = q)).UsePlatformDetect().With(new MacOSPlatformOptions { ShowInDock = false })
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        else Ended.Task.Wait();
        end.Cancel();
        store.Log("ended");
        return 0;
    }
}

internal sealed class TrayApp(Hub hub, Store store, Action<Action> quitWith) : Application
{
    private readonly NativeMenu _menu = new();
    private readonly TrayIcon _icon = new();
    private WindowIcon _calm = null!, _busy = null!, _alert = null!;
    private string _shown = "";
    private bool _waiting;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        quitWith(() => Dispatcher.UIThread.Post(() => desktop.Shutdown()));
        desktop.ShutdownRequested += (_, _) => hub.Closing(); // the person is signing out
        WindowIcon Load(string name) => new(Path.Combine(AppContext.BaseDirectory, "assets", name + ".png"));
        (_calm, _busy, _alert) = (Load("agent-tray"), Load("agent-tray-busy"), Load("agent-tray-alert"));
        _icon.Menu = _menu;
        _icon.Clicked += (_, _) => TrayMenu.OpenWindow();
        _menu.Opening += (_, _) => hub.Look();
        Update();
        TrayIcon.SetIcons(this, [_icon]);
        hub.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (_waiting) return; // several changes in a row make one update
            _waiting = true;
            DispatcherTimer.RunOnce(() => { _waiting = false; Update(); }, TimeSpan.FromMilliseconds(300));
        });
        base.OnFrameworkInitializationCompleted();
    }

    private void Update()
    {
        var view = hub.View();
        var (tip, busy, alert) = TrayMenu.Summary(view);
        var entries = TrayMenu.Build(view);
        string Look(IEnumerable<MenuEntry> l) => string.Concat(l.Select(e => $"{e.Text}|{e.Right}|{e.Checked}|{e.Request?.Command}({(e.Children is null ? "" : Look(e.Children))})"));
        // An open menu would close: it is only touched when something is different.
        if (tip + Look(entries) is var now && now == _shown) return;
        _shown = now;
        _icon.Icon = alert ? _alert : busy ? _busy : _calm;
        _icon.ToolTipText = tip;
        _menu.Items.Clear();
        Fill(_menu, entries);
    }

    private void Fill(NativeMenu menu, IEnumerable<MenuEntry> entries)
    {
        foreach (var e in entries)
        {
            if (e.Text.Length == 0) { menu.Items.Add(new NativeMenuItemSeparator()); continue; }
            var item = new NativeMenuItem((e.Right.Length > 0 ? $"{e.Text}   ·   {e.Right}" : e.Text).Replace("_", "__"))
            {
                IsEnabled = e.Enabled, ToggleType = e.Checked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None, IsChecked = e.Checked,
            };
            if (e.Children is { } c) { item.Menu = new(); Fill(item.Menu, c); }
            else if (e.Request is { } r) item.Click += (_, _) => Act(r);
            menu.Items.Add(item);
        }
    }

    private void Act(Request r)
    {
        if (r.Command == TrayMenu.Window) TrayMenu.OpenWindow(r.Text);
        else _ = Task.Run(async () =>
        {
            if (await hub.Handle(r) is { Ok: false, Error: { } e }) { store.Log($"menu: {e}"); Tell(e); }
        });
    }

    private static void Tell(string text)
    {
        var s = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/osascript", ["-e", "on run argv", "-e", "display notification (item 1 of argv) with title \"Agent Tray\"", "-e", "end run", text])
            : new ProcessStartInfo("notify-send", ["--app-name=Agent Tray", "Agent Tray", text]);
        try { Process.Start(s)?.Dispose(); } catch (System.ComponentModel.Win32Exception) { /* it is in the log */ }
    }
}
