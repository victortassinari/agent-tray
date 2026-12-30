using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>Local pipe between the resident, the window and the command line. Only this Windows user can open it; nothing listens on the network.</summary>
public static class Channel
{
    private static string Name => $"agent-tray-{WindowsIdentity.GetCurrent().User!.Value}{(Environment.GetEnvironmentVariable("AGENT_TRAY_HOME") is { Length: > 0 } h ? "-" + Store.KeyOf(h) : "")}";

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
            pipe.WaitForPipeDrain();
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
