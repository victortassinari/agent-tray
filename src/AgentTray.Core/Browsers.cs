using System.Diagnostics;

namespace AgentTray.Core;

/// <summary>A browser with its own profile for an agent or a group: its logins do not mix with the person's.</summary>
public sealed class Browsers(Store store)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> _windows = []; // the watch and the requests, at the same time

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

    /// <summary>Ends it, and says whether it did: a page with something not saved, or a download, may hold it. The profile stays, with its logins.</summary>
    public async Task<bool> Close(string key)
    {
        if (Window(key) == 0) return true;
        Desktop.Current.CloseBrowser(Argument(key));
        for (var i = 0; i < 50; i++)
        {
            await Task.Delay(200);
            _windows.TryRemove(key, out _);
            if (Window(key) != 0) continue;
            // It is still writing the profile: started again now, it would open in the one that is ending.
            for (var j = 0; j < 50 && File.Exists(Path.Combine(Profile(key), "lockfile")); j++) await Task.Delay(100);
            return true;
        }
        return false;
    }

    private readonly Dictionary<string, (string Titles, DateTime Since)> _quiet = [];

    /// <summary>Closes one that nobody uses: its agent rests, no program drives it, the person does not have it in front and no page changed for that long.</summary>
    internal async Task Rest(string key, BrowserConfig b, bool busy, TimeSpan after)
    {
        if (after <= TimeSpan.Zero || b.KeepOpen || busy || Window(key) == 0) { _quiet.Remove(key); return; }
        var (titles, front) = Desktop.Current.BrowserUse(Argument(key));
        if (front || Driven(b.Port) || !_quiet.TryGetValue(key, out var q) || q.Titles != titles) { _quiet[key] = (titles, DateTime.UtcNow); return; }
        if (DateTime.UtcNow - q.Since < after) return;
        _quiet.Remove(key);
        store.Log($"browser of {key}: {(await Close(key) ? "closed" : "did not close")} after {(int)after.TotalMinutes} minutes without use");
    }

    /// <summary>The same for a browser that Agent Tray did not open, by the profile in its command line.</summary>
    internal void Rest(string key, string argument, int port, TimeSpan after)
    {
        if (after <= TimeSpan.Zero) { _quiet.Remove(key); return; }
        var (titles, front) = Desktop.Current.BrowserUse(argument);
        if (front || titles.Length == 0 || Driven(port) || !_quiet.TryGetValue(key, out var q) || q.Titles != titles) { _quiet[key] = (titles, DateTime.UtcNow); return; }
        if (DateTime.UtcNow - q.Since < after) return;
        _quiet.Remove(key);
        Desktop.Current.CloseBrowser(argument);
        store.Log($"browser with {argument}: asked to close after {(int)after.TotalMinutes} minutes without use");
    }

    internal static bool Driven(int port) => port > 0 && System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
        .Any(c => c.LocalEndPoint.Port == port && c.State == System.Net.NetworkInformation.TcpState.Established);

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
