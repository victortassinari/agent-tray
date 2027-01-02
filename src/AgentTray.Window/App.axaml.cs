using System.Runtime.InteropServices;
using AgentTray.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace AgentTray.Window;

public sealed partial class App : Application
{
    [DllImport("user32")] private static extern int AllowSetForegroundWindow(int pid);

    [STAThread]
    public static int Main(string[] args)
    {
        var argument = args.FirstOrDefault() ?? "";
        // The person clicked here, so the window that is already open may come to the front.
        if (OperatingSystem.IsWindows()) _ = AllowSetForegroundWindow(-1);
        if (argument != "--computer" && !Channel.OnlyWindow(argument, a => Dispatcher.UIThread.Post(() => (Desktop?.MainWindow as MainWindow)?.Wake(a))).GetAwaiter().GetResult()) return 0;
        return Build().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }

    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect();

    private static IClassicDesktopStyleApplicationLifetime? Desktop => Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) => { new Store().Log($"window: {e.Exception}"); e.Handled = true; };
        if (Desktop is { } d)
        {
            StateView? state = null;
            // Off the UI thread: waiting on it here would never end.
            try { state = Task.Run(() => Channel.Send(new() { Command = "state" })).GetAwaiter().GetResult().State; }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { /* the window says so */ }
            Texts.Use(state?.Settings.Language ?? "system");
            UseTheme(state?.Settings.Theme ?? "light");
            d.MainWindow = d.Args is ["--computer", var host] && Remote.Valid(host) ? new RemoteWindow(host) : new MainWindow(state, d.Args?.FirstOrDefault());
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static bool Dark => Current?.ActualThemeVariant != ThemeVariant.Light;
    public static void UseTheme(string theme) => Current!.RequestedThemeVariant = theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
}

/// <summary>A text in the language in use: <c>{local:T 'Save', 'Salvar'}</c>.</summary>
public sealed class T(string en, string pt)
{
    public string ProvideValue() => Texts.T(en, pt);
}
