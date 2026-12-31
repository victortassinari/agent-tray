using System.Diagnostics;

namespace AgentTray.Core;

/// <summary>A browser with its own profile for an agent or a group: its logins do not mix with the person's.</summary>
public sealed class Browsers(Store store)
{
    private readonly Dictionary<string, nint> _windows = [];

    /// <summary>Shows the browser of <paramref name="key"/>, starting it if needed.</summary>
    public async Task Show(string key, BrowserConfig b, bool visible = true)
    {
        var h = Window(key);
        if (h == 0)
        {
            var exe = Desktop.Current.FindBrowser() ?? throw new InvalidOperationException("Neither Chrome nor Edge was found.");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add(Argument(key));
            start.ArgumentList.Add("--no-first-run");
            start.ArgumentList.Add("--no-default-browser-check");
            if (b.Port is > 1023 and < 65536)
            {
                start.ArgumentList.Add($"--remote-debugging-port={b.Port}"); // Chrome listens on 127.0.0.1 only
                start.ArgumentList.Add("--disable-backgrounding-occluded-windows");
            }
            if (Uri.TryCreate(b.StartPage, UriKind.Absolute, out var page) && page.Scheme is "https" or "http") start.ArgumentList.Add(b.StartPage);
            Process.Start(start)?.Dispose();
            for (var i = 0; i < 200 && h == 0; i++)
            {
                await Task.Delay(100);
                h = Desktop.Current.BrowserWindow(Argument(key));
                if (h > 0 && !Desktop.Current.IsWindowVisible(h)) h = 0; // still being built
            }
            if (h == 0) { store.Log($"browser window not found for {key}"); return; }
            _windows[key] = h;
        }
        if (visible) Desktop.Current.Show(h); else Desktop.Current.Hide(h);
    }

    public void Hide(string key) { if (Window(key) is var h and not 0) Desktop.Current.Hide(h); }
    public bool IsVisible(string key) => Window(key) is var h and not 0 && Desktop.Current.IsWindowVisible(h);

    /// <summary>Shown or hidden.</summary>
    public bool IsOpen(string key) => Window(key) != 0;

    private string Profile(string key) => store.PathOf("browsers", key);

    private string Argument(string key) => $"--user-data-dir={Profile(key)}";

    private nint Window(string key)
    {
        if (_windows.TryGetValue(key, out var h) && Desktop.Current.IsWindow(h)) return h;
        // After a restart of the tray, the browser may still be there, maybe hidden.
        h = Desktop.Current.BrowserWindow(Argument(key));
        if (h != 0) _windows[key] = h;
        return h;
    }

    public void ShowAll() { foreach (var h in _windows.Values.Where(h => Desktop.Current.IsWindow(h) && !Desktop.Current.IsWindowVisible(h))) Desktop.Current.Show(h); }
}
