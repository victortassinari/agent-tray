using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// The panel of another computer, seen from this one. It goes inside SSH from one end to the other, so there nothing is open to the network, and here it is only for this computer.
/// </summary>
public sealed class RemotePanel : IDisposable
{
    public const string Install = "curl -fsSL https://raw.githubusercontent.com/victortassinari/agent-tray/main/scripts/install.sh | bash";
    /// <summary>Where the command is, also when the PATH of the other side does not know it.</summary>
    private const string There = "PATH=\"$HOME/.local/bin:$PATH\"; export PATH; ";
    private readonly Process _tunnel;

    public string Address { get; }
    /// <summary>The address with a code in it, good for one sign-in.</summary>
    public string Entrance { get; }
    public string Host { get; }
    public Task Ended => _tunnel.WaitForExitAsync();

    private RemotePanel(string host, Process tunnel, int port, string code) => (Host, _tunnel, Address, Entrance) = (host, tunnel, $"http://127.0.0.1:{port}/", Passing(port, code));

    /// <summary>What comes after # stays in the browser: it goes to no server and to no record.</summary>
    public static string Link(int port, string? code) => $"http://127.0.0.1:{port}/{(code is null ? "" : "#code=" + code)}";
    /// <summary>The port of this way in will be of anybody when it ends. The page keeps the key only while it is open, and forgets it when the way falls.</summary>
    private static string Passing(int port, string code) => $"http://127.0.0.1:{port}/#way={code}";

    private static string Checked(string host) => Remote.Valid(host) ? host : throw new ArgumentException($"This computer name is not valid: {host}");

    /// <param name="asks">Whether ssh may ask the person, in this terminal, for what it needs. Without it, it only uses keys, and never takes a computer that it does not know.</param>
    private static ProcessStartInfo Ssh(bool asks, params string[] args)
    {
        var s = new ProcessStartInfo(Remote.Ssh ?? throw new InvalidOperationException("ssh was not found in PATH.")) { UseShellExecute = false, CreateNoWindow = !asks };
        foreach (var a in (string[])["-o", "ConnectTimeout=15", .. asks ? Array.Empty<string>() : ["-o", "BatchMode=yes"], .. args]) s.ArgumentList.Add(a);
        return s;
    }

    private static async Task<(int Code, string Output, string Error)> Run(bool asks, string host, string command, string? input = null)
    {
        var s = Ssh(asks, "-T", Checked(host), $"sh -c {Remote.Quote(There + command)}");
        (s.RedirectStandardOutput, s.RedirectStandardInput, s.RedirectStandardError) = (true, true, !asks);
        s.StandardInputEncoding = new UTF8Encoding(false);
        s.StandardOutputEncoding = Encoding.UTF8;
        using var p = Process.Start(s)!;
        using var limit = new CancellationTokenSource(asks ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(60));
        try
        {
            if (input is not null) await p.StandardInput.WriteAsync(input);
            p.StandardInput.Close();
            var (output, error) = (p.StandardOutput.ReadToEndAsync(limit.Token), asks ? Task.FromResult("") : p.StandardError.ReadToEndAsync(limit.Token));
            await p.WaitForExitAsync(limit.Token);
            return (p.ExitCode, await output, await error);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            return (255, "", e is IOException ? e.Message : Texts.T("It took too long to answer.", "Demorou demais para responder."));
        }
    }

    public static async Task<RemotePanel> Open(string host, bool asks = false)
    {
        var (code, output, error) = await Run(asks, host, "command -v atray >/dev/null || exit 97; atray start >/dev/null 2>&1; exec atray web --json --no-open --passing");
        if (code == 97) throw new RemoteNotReady(Texts.T($"Agent Tray is not installed in {host}.", $"O Agent Tray não está instalado em {host}."));
        if (code == 255) throw new RemoteNotReady(Texts.T($"SSH did not get into {host}.", $"O SSH não conseguiu entrar em {host}.") + (error.Trim() is { Length: > 0 } why ? "\n" + Agent.Short(why, 400) : ""));
        Response? r = null;
        // A profile over there may write something before it.
        try { r = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{')) is { } line ? JsonSerializer.Deserialize(line, WireJson.Default.Response) : null; } catch (JsonException) { }
        if (r is not { Ok: true, Web: { Port: > 0 and < 65536, Code: { } entrance } })
            throw new RemoteNotReady(Texts.T($"Agent Tray in {host} did not open its panel. It may be an older version.", $"O Agent Tray de {host} não abriu o painel. Pode ser uma versão antiga.") + "\n" + Agent.Short((r?.Error ?? error).Trim(), 400));
        // Another person of this computer may take the port before ssh does. ssh takes it first and only then runs something there, or ends: so this word, that nobody else knows, says that it is ours.
        var (port, word) = (Free(), Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
        var s = Ssh(asks, "-T", "-o", "ControlMaster=no", "-o", "ControlPath=none", "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3", "-L", $"127.0.0.1:{port}:127.0.0.1:{r.Web.Port}", Checked(host), $"sh -c 'echo {word}; exec cat >/dev/null'");
        (s.RedirectStandardInput, s.RedirectStandardOutput, s.RedirectStandardError) = (true, true, !asks);
        var tunnel = Process.Start(s)!;
        var said = asks ? Task.FromResult("") : tunnel.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(asks ? 300 : 40));
        try
        {
            while (await tunnel.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                if (line.Trim() == word) { _ = tunnel.StandardOutput.ReadToEndAsync(CancellationToken.None); return new(host, tunnel, port, entrance); }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { }
        End(tunnel);
        throw new RemoteNotReady(Texts.T($"The way to {host} did not open.", $"O caminho até {host} não abriu.") + "\n" + Agent.Short((await said).Trim(), 400));
    }

    /// <summary>Another one each time: a port that is known beforehand can be waited for.</summary>
    private static int Free() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    private static void End(Process p) { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } p.Dispose(); }
    public void Dispose() => End(_tunnel);

    /// <summary>Leaves a computer ready, in a terminal where the person answers ssh itself: the computer is known, it takes a key instead of a password, and Agent Tray is there.</summary>
    public static async Task Prepare(string host, Func<string, bool> ask, Action<string> say)
    {
        say(Texts.T($"1/3  Getting into {host}. ssh may ask whether this computer is the right one, and for its password: both are between you and ssh.",
            $"1/3  Entrando em {host}. O ssh pode perguntar se o computador é o certo e pedir a senha dele: as duas coisas ficam entre você e o ssh."));
        if ((await Run(false, host, "true")).Code != 0)
        {
            if ((await Run(true, host, "true")).Code != 0) throw new RemoteNotReady(Texts.T($"SSH did not get into {host}.", $"O SSH não conseguiu entrar em {host}."));
            if ((await Run(false, host, "true")).Code != 0 && ask(Texts.T("It asked for a password. Let it take a key of this computer from now on?", "Ele pediu senha. Passar a aceitar uma chave deste computador daqui em diante?"))) await GiveKey(host);
        }
        say(Texts.T($"2/3  Looking for Agent Tray in {host}.", $"2/3  Procurando o Agent Tray em {host}."));
        if ((await Run(true, host, "command -v atray >/dev/null && atray web --help >/dev/null 2>&1")).Code != 0)
        {
            say($"     {Install}");
            if (!ask(Texts.T("It is not there, or it is old. Run this command in that computer?", "Ele não está lá, ou é antigo. Rodar este comando naquele computador?"))) throw new RemoteNotReady(Texts.T("Nothing was installed.", "Nada foi instalado."));
            // With its own terminal: what it installs may ask for the password of an administrator.
            using var p = Process.Start(Ssh(true, "-t", Checked(host), $"bash -o pipefail -c {Remote.Quote(Install)}"))!;
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new RemoteNotReady(Texts.T("The installation did not end well.", "A instalação não terminou bem."));
        }
        say(Texts.T("3/3  Ready.", "3/3  Pronto."));
    }

    private static async Task GiveKey(string host)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var key = new[] { "id_ed25519.pub", "id_ecdsa.pub", "id_rsa.pub" }.Select(f => Path.Combine(folder, f)).FirstOrDefault(File.Exists);
        if (key is null)
        {
            Directory.CreateDirectory(folder);
            var maker = OperatingSystem.IsWindows() ? Path.Combine(Path.GetDirectoryName(Remote.Ssh!)!, "ssh-keygen.exe") : "ssh-keygen";
            using var p = Process.Start(new ProcessStartInfo(maker, ["-t", "ed25519", "-f", Path.Combine(folder, "id_ed25519")]) { UseShellExecute = false })!;
            await p.WaitForExitAsync();
            key = Path.Combine(folder, "id_ed25519.pub");
            if (p.ExitCode != 0 || !File.Exists(key)) throw new InvalidOperationException("The key was not made.");
        }
        var line = (await File.ReadAllTextAsync(key)).Trim();
        if (line.Contains('\n') || line.Contains("PRIVATE")) throw new InvalidOperationException($"This is not a public key: {key}");
        if ((await Run(true, host, "umask 077; mkdir -p ~/.ssh && { [ ! -s ~/.ssh/authorized_keys ] || [ -z \"$(tail -c1 ~/.ssh/authorized_keys)\" ] || echo >> ~/.ssh/authorized_keys; } && cat >> ~/.ssh/authorized_keys", line + "\n")).Code != 0)
            throw new RemoteNotReady(Texts.T("The key was not taken there.", "A chave não foi levada para lá."));
    }
}

/// <summary>Something has to be done in the other computer first.</summary>
public sealed class RemoteNotReady(string message) : InvalidOperationException(message);
