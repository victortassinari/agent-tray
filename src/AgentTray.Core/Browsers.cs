using System.Diagnostics;

namespace AgentTray.Core;

/// <summary>A browser with its own profile for an agent or a group: its logins do not mix with the person's.</summary>
public sealed class Browsers(Store store)
{
    private readonly Dictionary<string, nint> _windows = [];

    public static string? Find()
    {
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
        foreach (var tail in new[] { @"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" })
            foreach (var r in roots)
                if (File.Exists(Path.Combine(r, tail))) return Path.Combine(r, tail);
        return null;
    }

    /// <summary>Shows the browser of <paramref name="key"/>, starting it if needed.</summary>
    public async Task Show(string key, BrowserConfig b, bool visible = true)
    {
        var h = Window(key);
        if (h == 0)
        {
            var exe = Find() ?? throw new InvalidOperationException("Neither Chrome nor Edge was found.");
            var before = Native.Windows("Chrome_WidgetWin_1").Select(w => w.Handle).ToHashSet();
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add($"--user-data-dir={Profile(key)}");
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
                h = Native.Windows("Chrome_WidgetWin_1").FirstOrDefault(w => !before.Contains(w.Handle) && w.Title.Length > 0 && Native.IsWindowVisible(w.Handle) && Owns(w.Pid, key))?.Handle ?? 0;
            }
            if (h == 0) { store.Log($"browser window not found for {key}"); return; }
            _windows[key] = h;
        }
        if (visible) Native.Show(h); else Native.Hide(h);
    }

    public void Hide(string key) { if (Window(key) is var h and not 0) Native.Hide(h); }
    public bool IsVisible(string key) => Window(key) is var h and not 0 && Native.IsWindowVisible(h);

    private string Profile(string key) => store.PathOf("browsers", key);

    private bool Owns(int pid, string key) => Native.Details(pid)?.Args.Any(a => a.Equals($"--user-data-dir={Profile(key)}", StringComparison.OrdinalIgnoreCase)) == true;

    private nint Window(string key)
    {
        if (_windows.TryGetValue(key, out var h) && Native.IsWindow(h)) return h;
        // After a restart of the tray, the browser may still be there, maybe hidden.
        h = Native.Windows("Chrome_WidgetWin_1").FirstOrDefault(w => w.Title.Length > 0 && Owns(w.Pid, key))?.Handle ?? 0;
        if (h != 0) _windows[key] = h;
        return h;
    }

    public void ShowAll() { foreach (var h in _windows.Values.Where(Native.IsWindow)) Native.Show(h); }
}
