using System.Net;
using System.Net.Sockets;
using AgentTray.Core;
using AgentTray.Web;

// The web panel: a program apart, that the resident starts, and that ends with it. It listens only on this computer.
Inherited.Clean();
// The terminal where Agent Tray was started may close, as an SSH session does. Only the end of Agent Tray ends this.
using var gone = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGHUP, c => c.Cancel = true);
using var stop = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, c => c.Cancel = true);
var port = Array.IndexOf(args, "--port") is var at and >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var asked) ? asked : 7391;
// Another person of the same computer may have this port already: the next ones serve too.
WebApplication? app = null;
for (var last = port + 9; ; port++)
{
    app = Site.Build(port, r => Channel.Send(r, 5000));
    try { await app.StartAsync(); break; }
    catch (Exception e) when (e is IOException or SocketException)
    {
        await app.DisposeAsync();
        if (!args.Contains("--only") && port < last && port < 65535) continue;
        Console.WriteLine(Texts.T("The port is in use by another program. Choose another one: atray web port <number>", "A porta está em uso por outro programa. Escolha outra: atray web port <número>"));
        return 1;
    }
}
Console.WriteLine($"listening {port}");
Console.Out.Flush();
// Who started it keeps this open, and never writes: when it ends, for any reason, so does this.
_ = Task.Run(() => { try { while (Console.In.Read() >= 0) { } } catch (IOException) { } app.Lifetime.StopApplication(); });
await app.WaitForShutdownAsync();
return 0;
