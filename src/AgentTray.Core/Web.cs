using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AgentTray.Core;

/// <summary>A browser that signed in to the web panel. Only a digest of its key is written down.</summary>
public sealed class WebDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Hash { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Seen { get; set; }
    /// <summary>It came by a way of SSH that lasts as long as its window, and will not come back.</summary>
    public bool Passing { get; set; }
    /// <summary>The person asked for its code, and not an agent.</summary>
    public bool Own { get; set; }
}

public sealed class WebView
{
    public bool Running { get; set; }
    public int Port { get; set; }
    /// <summary>Good for one sign-in, for a few minutes.</summary>
    public string? Code { get; set; }
    public List<WebDevice> Devices { get; set; } = [];
    public List<string> Hosts { get; set; } = [];
}

/// <summary>
/// Who may use the web panel. There is no password: a code, given by who is already in the computer, is good for one sign-in, and the browser gets a key of its own,
/// that can be taken away. Whoever has a key does what the person does.
/// </summary>
internal sealed class WebAccess(Store store)
{
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    internal static readonly TimeSpan CodeLasts = TimeSpan.FromMinutes(10), DeviceLasts = TimeSpan.FromDays(30), PassingLasts = TimeSpan.FromMinutes(45);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset Until, bool Passing, bool Own)> _codes = [];
    private List<WebDevice>? _devices;
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    private string File => store.PathOf("web.json");
    /// <summary>Under the lock.</summary>
    private List<WebDevice> All => _devices ??= Store.Read(File, FileJson.Default.ListWebDevice);
    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    private void Save() => Store.Write(File, All, FileJson.Default.ListWebDevice);

    /// <summary>A hundred bits: it cannot be guessed in the minutes that it lasts.</summary>
    internal string NewCode(bool passing = false, bool own = false)
    {
        var code = RandomNumberGenerator.GetString(Letters, 20);
        lock (_lock)
        {
            foreach (var old in _codes.Where(c => c.Value.Until <= Now()).Select(c => c.Key).ToList()) _codes.Remove(old);
            if (_codes.Count >= 50) _codes.Clear();
            _codes[Hash(code)] = (Now() + CodeLasts, passing, own);
        }
        return string.Join('-', code.Chunk(5).Select(c => new string(c)));
    }

    /// <summary>The key of a new browser, or null when the code is not good.</summary>
    internal string? Login(string code, string name)
    {
        code = new(code.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        lock (_lock)
        {
            if (!_codes.Remove(Hash(code), out var given) || given.Until <= Now()) return null;
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            name = new(name.Where(c => !char.IsControl(c)).Take(60).ToArray());
            All.RemoveAll(Over);
            All.Add(new() { Passing = given.Passing, Own = given.Own, Id = Store.NewId(), Name = name.Length > 0 ? name : "browser", Hash = Hash(key), Created = Now(), Seen = Now() });
            Save();
            return key;
        }
    }

    private bool Over(WebDevice d) => Now() - d.Seen > (d.Passing ? PassingLasts : DeviceLasts);

    internal bool Check(string key)
    {
        if (key.Length is 0 or > 200) return false;
        var hash = Hash(key);
        lock (_lock)
        {
            if (All.FirstOrDefault(d => d.Hash == hash) is not { } device) return false;
            var idle = Now() - device.Seen;
            if (Over(device)) { All.Remove(device); Save(); return false; }
            if (idle > TimeSpan.FromMinutes(10)) { device.Seen = Now(); Save(); }
            return true;
        }
    }

    /// <summary>Whether this browser is of the person. One from before this was written down is not known, and has to come in again.</summary>
    internal bool Owns(string key)
    {
        if (!Check(key)) return false;
        var hash = Hash(key);
        lock (_lock) return All.Any(d => d.Hash == hash && d.Own);
    }

    /// <summary>Takes a browser away by its id or its own key; "all" takes them all.</summary>
    internal int Revoke(string which)
    {
        lock (_lock)
        {
            var hash = Hash(which);
            // A browser that is taken away may have asked for codes before.
            _codes.Clear();
            var n = All.RemoveAll(d => which == "all" || d.Id == which || d.Hash == hash);
            if (n > 0) Save();
            return n;
        }
    }

    /// <summary>Without the digests, that nobody has to see.</summary>
    internal List<WebDevice> Devices()
    {
        lock (_lock) return [.. All.Where(d => !Over(d)).OrderByDescending(d => d.Seen).Select(d => new WebDevice { Id = d.Id, Name = d.Name, Created = d.Created, Seen = d.Seen })];
    }
}

/// <summary>The program of the web panel, apart from the resident, which stays light. It ends with the resident: it notices when its input closes.</summary>
internal sealed class WebProgram(Store store) : IDisposable
{
    private readonly SemaphoreSlim _one = new(1);
    private Process? _process;
    private bool _wanted;

    internal int Port { get; private set; }
    /// <summary>0 when it is not running: its number may be of another program after it ends.</summary>
    internal int Pid => _process is { HasExited: false } p ? p.Id : 0;
    internal bool Running => _process is { HasExited: false };

    private static string Exe => Path.Combine(AppContext.BaseDirectory, "AgentTray.Web" + (OperatingSystem.IsWindows() ? ".exe" : ""));

    internal async Task Start(int port, bool only = false)
    {
        await _one.WaitAsync();
        try
        {
            _wanted = true;
            if (Running) return;
            if (!File.Exists(Exe)) throw new InvalidOperationException($"The program of the web panel is not here: {Exe}");
            var start = new ProcessStartInfo(Exe, ["--port", port.ToString(), .. only ? (string[])["--only"] : []]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory };
            var p = Process.Start(start)!;
            string? said = null;
            try { said = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)); } catch (TimeoutException) { }
            if (said?.Split(' ') is not ["listening", var at] || !int.TryParse(at, out var its))
            {
                if (!p.HasExited) p.Kill(true);
                p.Dispose();
                throw new InvalidOperationException(said is { Length: > 0 } ? said : "The web panel did not start.");
            }
            (_process, Port) = (p, its);
            _ = Task.Run(() => Watch(p, its));
            store.Log($"web panel on 127.0.0.1:{its}");
        }
        finally { _one.Release(); }
    }

    private async Task Watch(Process p, int port)
    {
        try { while (await p.StandardOutput.ReadLineAsync() is not null) { } } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        try { await p.WaitForExitAsync(); } catch (InvalidOperationException) { return; }
        if (!_wanted || _process != p) return;
        store.Log("web panel: ended by itself, and starts again");
        await Task.Delay(3000);
        try { if (_wanted) await Start(port, true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { store.Log($"web panel: {e.Message}"); }
    }

    internal void Stop()
    {
        _wanted = false;
        if (_process is not { } p) return;
        _process = null;
        try { p.StandardInput.Close(); if (!p.WaitForExit(2000)) p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
        p.Dispose();
    }

    public void Dispose() => Stop();
}
