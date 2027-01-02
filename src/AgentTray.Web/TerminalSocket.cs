using System.ComponentModel;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AgentTray.Core;

namespace AgentTray.Web;

/// <summary>
/// A terminal in a page. On Linux it is another view of the same tmux, so it is the terminal itself. On Windows its window belongs to Windows Terminal, and what comes here is a copy of
/// its console, that also takes the keys. What is binary is the terminal; what is text is about it.
/// </summary>
internal static class TerminalSocket
{
    /// <summary>How much may be on its way before the page says that it drew it.</summary>
    private const int Ahead = 1 << 20;

    internal static async Task Serve(WebSocket s, Door door, Func<Request, Task<Response>> ask, CancellationToken gone)
    {
        if (await Sockets.Hello(s, door, gone) is not var (key, hello)) return;
        var id = hello.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
        var (columns, rows) = (Number(hello, "columns", 120), Number(hello, "rows", 32));
        Response r;
        try { r = await ask(new() { Command = "view", Id = id }); }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { r = new() { Ok = false, Error = "Agent Tray is not running." }; }
        IView? view = null;
        var why = r.Error;
        if (r.Ok)
            try { view = Open(r, columns, rows); why = view is null ? Texts.T("This terminal can only be seen in its own window.", "Este terminal só pode ser visto na janela dele.") : null; }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException) { why = e.Message; }
        if (view is null) { await Close(s, why ?? "error"); return; }
        using var over = CancellationTokenSource.CreateLinkedTokenSource(gone);
        _ = Sockets.Watch(key, door, over);
        using (view)
        {
            long sent = 0, drawn = 0;
            using var room = new SemaphoreSlim(0);
            await s.SendAsync(Encoding.UTF8.GetBytes($$"""{"kind":"{{view.Kind}}"}"""), WebSocketMessageType.Text, true, over.Token);
            var output = Task.Run(async () =>
            {
                try
                {
                    var buffer = new byte[32 * 1024];
                    while (await view.Read(buffer, over.Token) is var n and > 0)
                    {
                        await s.SendAsync(buffer.AsMemory(0, n), WebSocketMessageType.Binary, true, over.Token);
                        sent += n;
                        while (sent - Interlocked.Read(ref drawn) > Ahead) await room.WaitAsync(over.Token);
                    }
                    await Close(s, "");
                }
                catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException) { }
                finally { try { over.CancelAfter(1000); } catch (ObjectDisposedException) { } }
            }, CancellationToken.None);
            try
            {
                var buffer = new byte[256 * 1024];
                while (await Sockets.Next(s, buffer, over.Token) is var (type, bytes))
                {
                    if (type == WebSocketMessageType.Binary) { await view.Write(bytes); continue; }
                    using var j = JsonDocument.Parse(bytes);
                    if (j.RootElement.TryGetProperty("columns", out _)) view.Resize(Number(j.RootElement, "columns", 120), Number(j.RootElement, "rows", 32));
                    if (j.RootElement.TryGetProperty("drawn", out var d) && d.TryGetInt64(out var total)) { Interlocked.Exchange(ref drawn, total); if (room.CurrentCount == 0) room.Release(); }
                }
            }
            finally { await over.CancelAsync(); view.Dispose(); await output; }
        }
    }

    private static int Number(JsonElement e, string name, int otherwise) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Clamp(n, 2, 500) : otherwise;

    /// <summary>The reason goes in a message: in the closing itself there is little room.</summary>
    private static async Task Close(WebSocket s, string why)
    {
        using var m = new MemoryStream();
        using (var j = new Utf8JsonWriter(m)) { j.WriteStartObject(); j.WriteString("ended", why); j.WriteEndObject(); }
        try
        {
            using var limit = new CancellationTokenSource(3000);
            await s.SendAsync(m.ToArray(), WebSocketMessageType.Text, true, limit.Token);
            await s.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private static IView? Open(Response r, int columns, int rows)
    {
        if (OperatingSystem.IsLinux() && Desktop.Current.AttachCommand(r.Id!) is var (exe, args)) return new TmuxView(exe, args, columns, rows);
        return OperatingSystem.IsWindows() && r.Pid is { } pid ? new ConsoleView(pid) : null;
    }

    private interface IView : IDisposable
    {
        string Kind { get; }
        ValueTask<int> Read(Memory<byte> buffer, CancellationToken end);
        ValueTask Write(ReadOnlyMemory<byte> bytes);
        void Resize(int columns, int rows);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private sealed class TmuxView : IView
    {
        private readonly Pty _pty;
        internal TmuxView(string exe, List<string> args, int columns, int rows)
        {
            var mine = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "");
            mine.Remove("TMUX");
            (mine["TERM"], mine["COLORTERM"]) = ("xterm-256color", "truecolor");
            _pty = Pty.Open(exe, ["-u", .. args], mine, columns, rows);
        }
        public string Kind => "tmux";
        // Reading a terminal blocks, so it has a thread while it lasts; closing it wakes it up.
        public async ValueTask<int> Read(Memory<byte> buffer, CancellationToken end)
        {
            try { return await Task.Factory.StartNew(() => _pty.Stream.Read(buffer.Span), end, TaskCreationOptions.LongRunning, TaskScheduler.Default); }
            catch (IOException) { return 0; } // that is how Linux says that the program ended
        }
        public async ValueTask Write(ReadOnlyMemory<byte> bytes) => await Task.Run(() => _pty.Stream.Write(bytes.Span));
        public void Resize(int columns, int rows) => _pty.Resize(columns, rows);
        public void Dispose() => _pty.Dispose();
    }

    private sealed class ConsoleView : IView
    {
        private readonly Process _helper;
        internal ConsoleView(int pid) => _helper = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "atray.exe"), ["console", pid.ToString()])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        public string Kind => "console";
        public ValueTask<int> Read(Memory<byte> buffer, CancellationToken end) => _helper.StandardOutput.BaseStream.ReadAsync(buffer, end);
        public async ValueTask Write(ReadOnlyMemory<byte> bytes) { await _helper.StandardInput.BaseStream.WriteAsync(bytes); await _helper.StandardInput.BaseStream.FlushAsync(); }
        public void Resize(int columns, int rows) { } // its window says the size
        public void Dispose()
        {
            try { if (!_helper.HasExited) _helper.Kill(); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            _helper.Dispose();
        }
    }
}
