using AgentTray.Core;

namespace AgentTray;

internal static class Program
{
    public static Store Store { get; private set; } = null!;

    /// <summary>Does what the menu asked without holding the icon; what goes wrong is told in a balloon.</summary>
    public static void Act(Hub hub, Request r) => _ = Task.Run(async () =>
    {
        if (await hub.Handle(r) is { Ok: false, Error: { } e }) { Store.Log($"menu: {e}"); Tray.Balloon(e); }
    });

    [STAThread]
    private static int Main(string[] args)
    {
        Inherited.Clean();
        Store = new Store();
        // One per user and per data folder.
        using var only = new Mutex(true, $"Local\\AgentTray-{Store.KeyOf(Store.Folder)}", out var first);
        if (!first)
        {
            if (!args.Contains("--quiet")) TrayMenu.OpenWindow();
            return 0;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Store.Log($"fatal: {e.ExceptionObject}");
        using var end = new CancellationTokenSource();
        using var hub = new Hub(Store);
        Texts.Use(hub.Settings.Language);
        hub.QuitAsked += Tray.Quit;
        hub.Start();
        _ = Task.Run(() => { try { Skill.Refresh(); } catch (Exception e) { Store.Log($"skill: {e.Message}"); } }); // who installed it gets the one of this version
        _ = Task.Run(() => Channel.Serve(hub, Store, end.Token));
        // Most of the memory of a .NET program is from starting it: give it back.
        _ = Task.Delay(20_000).ContinueWith(_ => { GC.Collect(2, GCCollectionMode.Aggressive, true, true); });
        Store.Log("started");
        Tray.Run(hub);
        end.Cancel();
        Store.Log("ended");
        return 0;
    }
}
