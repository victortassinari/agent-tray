using System.Windows;
using System.Windows.Media;
using AgentTray.Core;
using MaterialDesignThemes.Wpf;

namespace AgentTray.Window;

public partial class App : Application
{
    private Mutex? _only;
    private EventWaitHandle? _wake;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) => { new Store().Log($"window: {x.Exception}"); x.Handled = true; };
        var name = "Local\\AgentTrayWindow-" + Store.KeyOf(new Store().Folder);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-wake");
        _only = new Mutex(true, name, out var first);
        if (!first) { _wake.Set(); Shutdown(); return; }

        StateView? state = null;
        try { state = (await Channel.Send(new() { Command = "state" })).State; }
        catch (Exception x) when (x is TimeoutException or System.IO.IOException) { /* the window says so */ }
        Texts.Use(state?.Settings.Language ?? "system");
        UseTheme(state?.Settings.Theme ?? "system");
        var w = new MainWindow(state, e.Args.FirstOrDefault());
        MainWindow = w;
        TitleBar(w);
        w.Show();
        _ = Task.Run(() => { while (_wake.WaitOne()) Dispatcher.Invoke(() => { if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); }); });
    }

    [System.Runtime.InteropServices.DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    public static void TitleBar(System.Windows.Window w, bool? dark = null)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
        var on = (dark ?? new PaletteHelper().GetTheme().GetBaseTheme() == BaseTheme.Dark) ? 1 : 0;
        _ = DwmSetWindowAttribute(h, 20, on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
    }

    public static bool Dark { get; private set; } = true;

    public static void UseTheme(string theme)
    {
        var p = new PaletteHelper();
        var t = p.GetTheme();
        t.SetBaseTheme(theme switch { "light" => BaseTheme.Light, "dark" => BaseTheme.Dark, _ => Theme.GetSystemTheme() ?? BaseTheme.Dark });
        var dark = Dark = t.GetBaseTheme() == BaseTheme.Dark;
        Color C(string x) => (Color)ColorConverter.ConvertFromString(x);
        // Material 3 surfaces with a hint of the brand color; on dark the purple is lighter, to be read as text.
        t.SetPrimaryColor(C(dark ? "#B69DFF" : "#6A3DE8"));
        t.Background = C(dark ? "#141218" : "#F7F4FC");
        t.Foreground = C(dark ? "#E9E3EE" : "#1D1B20");
        t.Cards.Background = C(dark ? "#221F29" : "#FFFFFF");
        p.SetTheme(t);
        foreach (System.Windows.Window w in Current.Windows) TitleBar(w, dark);
    }
}

/// <summary>A text in the language in use: <c>{local:T 'Save', 'Salvar'}</c>.</summary>
[System.Windows.Markup.MarkupExtensionReturnType(typeof(string))]
public sealed class T(string en, string pt) : System.Windows.Markup.MarkupExtension
{
    public override object ProvideValue(IServiceProvider _) => Texts.T(en, pt);
}
