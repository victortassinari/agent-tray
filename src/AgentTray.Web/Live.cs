using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AgentTray.Core;

namespace AgentTray.Web;

/// <summary>Tells each open page what changed. One question to the resident serves all of them, and nobody asks while there is no page.</summary>
internal sealed class Live(Func<Request, Task<Response>> ask, CancellationToken end)
{
    private readonly Lock _lock = new();
    private readonly List<Channel<byte[]>> _pages = [];
    private readonly SemaphoreSlim _hurry = new(0, 1);
    private byte[]? _last;
    private bool _going;

    /// <summary>Someone did something: what came of it is shown now, and not in the next round.</summary>
    internal void Hurry() { try { _hurry.Release(); } catch (SemaphoreFullException) { } }

    internal async Task Serve(WebSocket s, Door door, CancellationToken gone)
    {
        if (await Sockets.Hello(s, door, gone) is not var (key, _)) return;
        using var over = CancellationTokenSource.CreateLinkedTokenSource(gone);
        // A page that is slow gets only the newest.
        var mine = System.Threading.Channels.Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock)
        {
            _pages.Add(mine);
            if (_last is { } now) mine.Writer.TryWrite(now);
            if (!_going) { _going = true; _ = Task.Run(Round, CancellationToken.None); }
        }
        _ = Sockets.Watch(key, door, over);
        try
        {
            var write = Task.Run(async () => { await foreach (var m in mine.Reader.ReadAllAsync(over.Token)) await s.SendAsync(m, WebSocketMessageType.Text, true, over.Token); }, over.Token);
            var buffer = new byte[256];
            while (await Sockets.Next(s, buffer, over.Token) is not null) { } // it only says that it is there
            await over.CancelAsync();
        }
        finally { lock (_lock) _pages.Remove(mine); }
    }

    private async Task Round()
    {
        var (said, machine, round) = ("", "{}", 0);
        while (!end.IsCancellationRequested)
        {
            lock (_lock) if (_pages.Count == 0) { (_going, _last) = (false, null); return; }
            string now;
            try
            {
                var state = JsonSerializer.Serialize(await ask(new() { Command = "state" }), WireJson.Default.Response);
                if (round++ % 3 == 0) machine = Machine.Now();
                now = $$"""{"state":{{state}},"machine":{{machine}}}""";
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { now = """{"gone":true}"""; }
            if (now != said)
            {
                said = now;
                var bytes = Encoding.UTF8.GetBytes(now);
                lock (_lock) { _last = bytes; foreach (var p in _pages) p.Writer.TryWrite(bytes); }
            }
            try { await _hurry.WaitAsync(1500, end); } catch (OperationCanceledException) { return; }
        }
    }
}

/// <summary>How the computer itself is.</summary>
internal static class Machine
{
    private static (long Busy, long All) _before;

    internal static string Now()
    {
        using var m = new MemoryStream();
        using (var j = new Utf8JsonWriter(m))
        {
            j.WriteStartObject();
            j.WriteString("name", Environment.MachineName);
            j.WriteString("user", Environment.UserName);
            j.WriteString("system", OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux");
            j.WriteString("version", typeof(Hub).Assembly.GetName().Version?.ToString(3));
            j.WriteNumber("cores", Environment.ProcessorCount);
            j.WriteNumber("up", Environment.TickCount64 / 1000);
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    var f = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(long.Parse).ToArray();
                    var (all, busy) = (f.Sum(), f.Sum() - f[3] - f[4]);
                    if (_before.All > 0 && all > _before.All) j.WriteNumber("cpu", (int)Math.Round(100.0 * (busy - _before.Busy) / (all - _before.All)));
                    _before = (busy, all);
                    var memory = File.ReadLines("/proc/meminfo").Select(l => l.Split(':')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => long.TryParse(p[1].Trim().Split(' ')[0], out var n) ? n : 0);
                    j.WriteNumber("memory", memory["MemTotal"] / 1024);
                    j.WriteNumber("memoryUsed", (memory["MemTotal"] - memory.GetValueOrDefault("MemAvailable")) / 1024);
                }
                else if (GC.GetGCMemoryInfo() is { TotalAvailableMemoryBytes: > 0 } g)
                {
                    j.WriteNumber("memory", g.TotalAvailableMemoryBytes >> 20);
                    j.WriteNumber("memoryUsed", g.MemoryLoadBytes >> 20);
                }
                var disk = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory)! : "/");
                j.WriteNumber("disk", disk.TotalSize >> 20);
                j.WriteNumber("diskUsed", (disk.TotalSize - disk.AvailableFreeSpace) >> 20);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { /* the rest is enough */ }
            j.WriteEndObject();
        }
        return Encoding.UTF8.GetString(m.ToArray());
    }
}
