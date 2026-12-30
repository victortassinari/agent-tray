using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>Local pipe between the resident, the window and the command line. Only this user can open it; nothing listens on the network.</summary>
public static class Channel
{
    private static string Name => NameOf("");

    private static string NameOf(string what)
    {
        var home = Environment.GetEnvironmentVariable("AGENT_TRAY_HOME") is { Length: > 0 } h ? h : null;
        if (OperatingSystem.IsWindows()) return $"agent-tray{what}-{WindowsIdentity.GetCurrent().User!.Value}{(home is null ? "" : "-" + Store.KeyOf(home))}";
        // A path of a socket has at most 104 characters on macOS, and the default place already takes half of it.
        return $"/tmp/agent-tray{what}-{Environment.UserName}-{Store.KeyOf(home ?? "")}.sock";
    }

    /// <summary>
    /// There is one window: a second one passes its argument to the first and gives up. Returns false when there was already one;
    /// otherwise calls <paramref name="asked"/> with what later ones ask for.
    /// </summary>
    public static async Task<bool> OnlyWindow(string argument, Action<string> asked)
    {
        var name = NameOf("-window");
        try
        {
            await using var first = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await first.ConnectAsync(150);
            await first.WriteAsync(Encoding.UTF8.GetBytes(argument + "\n"));
            return false;
        }
        catch (Exception e) when (e is TimeoutException or IOException) { /* this is the first */ }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync();
                    using var r = new StreamReader(pipe);
                    if (await r.ReadLineAsync() is { } line) asked(line);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(1000); }
            }
        });
        return true;
    }

    public static async Task Serve(Hub hub, Store store, CancellationToken end)
    {
        while (!end.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(end);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => Answer(connected, hub, store), end);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException e) { store.Log($"pipe: {e.Message}"); await Task.Delay(500, CancellationToken.None); }
            finally { pipe?.Dispose(); }
        }
    }

    private static async Task Answer(NamedPipeServerStream pipe, Hub hub, Store store)
    {
        await using var _ = pipe;
        try
        {
            using var r = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
            if (await r.ReadLineAsync() is not { } line) return;
            var answer = JsonSerializer.Deserialize(line, WireJson.Default.Request) is { } q ? await hub.Handle(q) : new Response { Ok = false, Error = "empty" };
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(answer, WireJson.Default.Response) + "\n"));
            if (OperatingSystem.IsWindows()) pipe.WaitForPipeDrain();
        }
        catch (Exception e) when (e is IOException or JsonException) { store.Log($"pipe: {e.GetType().Name}"); }
    }

    public static async Task<Response> Send(Request q, int timeout = 3000)
    {
        await using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(q, WireJson.Default.Request) + "\n"));
        using var r = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
        return await r.ReadLineAsync() is { } line ? JsonSerializer.Deserialize(line, WireJson.Default.Response)! : new() { Ok = false, Error = "Agent Tray did not answer." };
    }
}
