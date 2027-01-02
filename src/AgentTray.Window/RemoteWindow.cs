using System.Diagnostics;
using AgentTray.Core;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AgentTray.Window;

/// <summary>The panel of another computer, in a window of its own. The way to it goes inside SSH, and is made again when it falls: the page stays where it was.</summary>
public sealed class RemoteWindow : Avalonia.Controls.Window
{
    private readonly string _host;
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _text = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _going = new() { IsIndeterminate = true, Width = 220 };
    private readonly Button _prepare, _again;
    private readonly Border _message;
    private readonly Panel _all = new();
    private readonly CancellationTokenSource _end = new();
    private NativeWebView? _page;
    private RemotePanel? _panel;
    private string _address = "";

    public RemoteWindow(string host)
    {
        _host = host;
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ($"{host} · Agent Tray", 1280, 820, 360, 400, WindowStartupLocation.CenterScreen);
        Icon = new(AssetLoader.Open(new Uri("avares://AgentTray.Window/agent-tray.png")));
        _prepare = new() { Content = Texts.T("Prepare this computer", "Preparar este computador"), Classes = { "main" } };
        _again = new() { Content = Texts.T("Try again", "Tentar de novo"), Classes = { "flat" } };
        _again.Click += (_, _) => _ = Connect();
        _prepare.Click += async (_, _) => await Prepare();
        _message = new()
        {
            Child = new StackPanel
            {
                MaxWidth = 560, Spacing = 16, Margin = new(24), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _title, _text, _going, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { _again, _prepare } } },
            },
        };
        _all.Children.Add(_message);
        Content = _all;
        Opened += (_, _) => _ = Connect();
        Closed += (_, _) => { _end.Cancel(); _panel?.Dispose(); };
    }

    private void Say(string title, string text, bool going)
    {
        (_title.Text, _text.Text, _going.IsVisible, _prepare.IsVisible, _again.IsVisible) = (title, text, going, !going, !going);
        // The page is a window of the system over this one, so one of them is shown at a time.
        _message.IsVisible = true;
        if (_page is not null) _page.IsVisible = false;
    }

    private async Task Connect()
    {
        for (var tries = 0; !_end.IsCancellationRequested; tries++)
        {
            Say(tries == 0 ? Texts.T($"Connecting to {_host}", $"Conectando a {_host}") : Texts.T($"The connection with {_host} fell", $"A conexão com {_host} caiu"), tries == 0 ? "" : Texts.T("Trying again. What is running there goes on.", "Tentando de novo. O que está rodando lá continua."), true);
            try { _panel = await Task.Run(() => RemotePanel.Open(_host)); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or System.ComponentModel.Win32Exception)
            {
                if (_page is null || tries > 60) { Say(Texts.T($"{_host} is not ready", $"{_host} ainda não está pronto"), e.Message, false); return; }
                try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 + tries * 2)), _end.Token); } catch (OperationCanceledException) { }
                continue;
            }
            if (_end.IsCancellationRequested) { _panel.Dispose(); return; }
            tries = 0;
            Show(_panel);
            await _panel.Ended;
            _panel.Dispose();
        }
    }

    private void Show(RemotePanel panel)
    {
        if (_page is null || _address != panel.Address)
        {
            var at = "";
            if (_page is not null)
            {
                try { at = _page.Source?.Fragment is ['#', '/', ..] f ? "&at=" + f[1..] : ""; } catch (InvalidOperationException) { }
                _all.Children.Remove(_page);
            }
            _address = panel.Address;
            try
            {
                _page = new();
                _page.EnvironmentRequested += (_, e) => { if (e is WindowsWebView2EnvironmentRequestedEventArgs w) w.UserDataFolder = new Store().PathOf("panel"); };
                // Only the panel is shown here. Any other address is for the browser of the person.
                _page.NavigationStarted += (_, e) => { if (e.Request is { } to && !Inside(to)) { e.Cancel = true; Outside(to); } };
                _page.NewWindowRequested += (_, e) => { e.Handled = true; if (e.Request is { } to) Outside(to); };
                _all.Children.Add(_page);
                _page.Source = new(panel.Entrance + at);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                new Store().Log($"window: {e.Message}");
                _page = null;
                Desktop.Browse(panel.Entrance);
                Say(_host, Texts.T("It is open in your browser. Keep this window open: it is the way to that computer.", "Está aberto no seu navegador. Deixe esta janela aberta: ela é o caminho até aquele computador."), true);
                return;
            }
        }
        (_page.IsVisible, _message.IsVisible) = (true, false);
    }

    private bool Inside(Uri to) => to.GetLeftPart(UriPartial.Authority) + "/" == _address || to.Scheme == "about";
    private static void Outside(Uri to) { if (to.Scheme is "http" or "https") Desktop.Browse(to.AbsoluteUri); }

    private async Task Prepare()
    {
        if (!Remote.Valid(_host)) return;
        if (!OperatingSystem.IsWindows())
        {
            Say(Texts.T("In a terminal, run:", "Num terminal, rode:"), $"atray connect {_host} --setup", false);
            return;
        }
        Say(Texts.T($"Preparing {_host}", $"Preparando {_host}"), Texts.T("Answer in the terminal that opened.", "Responda no terminal que abriu."), true);
        // The name was checked, and has nothing that cmd takes as a command.
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"\"{Path.Combine(AppContext.BaseDirectory, "atray.exe")}\" connect {_host} --setup & pause\"") { UseShellExecute = true });
        if (p is not null) await p.WaitForExitAsync();
        await Connect();
    }

    /// <summary>In another process: it stays open when the window of this computer closes.</summary>
    public static void Open(string host) =>
        Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "AgentTray.Window" + (OperatingSystem.IsWindows() ? ".exe" : "")), ["--computer", host]) { UseShellExecute = false })?.Dispose();
}

/// <summary>The computers that have Agent Tray, to see and control from here.</summary>
public sealed class ComputersDialog : FormDialog
{
    private readonly ListBox _list;
    private readonly TextBox _name;
    private string _chosen = "";

    public ComputersDialog(StateView? s) : base(s, Texts.T("Computers", "Computadores"), Texts.T("Connect", "Conectar"))
    {
        Note(Texts.T("See and control the Agent Tray of another computer, as a server without a screen: its agents, its terminals and its messages. It goes by SSH, and nothing is opened to the internet.",
            "Veja e controle o Agent Tray de outro computador, como um servidor sem tela: os agentes, os terminais e as mensagens de lá. Vai por SSH, e nada é aberto para a internet."));
        _list = Field(Texts.T("Choose one", "Escolha um"), new ListBox { MaxHeight = 240, Classes = { "plain", "rows" } });
        foreach (var h in State.Settings.Computers.Concat(State.Hosts).Distinct()) _list.Items.Add(new ListBoxItem { Content = h, Tag = h });
        _list.DoubleTapped += async (_, _) => await Accept();
        _name = Text(Texts.T("Or write its address", "Ou escreva o endereço"), "", Texts.T("A name of your SSH configuration, or user@address", "Um nome da sua configuração do SSH, ou usuario@endereço"));
        _list.IsVisible = _list.Items.Count > 0;
    }

    protected internal override async Task<(Request, string)> Build()
    {
        _chosen = _name.Text?.Trim() is { Length: > 0 } typed ? typed : (_list.SelectedItem as ListBoxItem)?.Tag as string ?? throw new ArgumentException(Texts.T("Choose a computer, or write its address.", "Escolha um computador ou escreva o endereço."));
        if (!Remote.Valid(_chosen)) throw new ArgumentException(Texts.T("This address is not valid. Use a name, or user@address.", "Este endereço não é válido. Use um nome, ou usuario@endereço."));
        var x = (await Send(new() { Command = "state" })).State!;
        if (x.Settings.Computers.Contains(_chosen)) return (new() { Command = "state" }, "");
        x.Settings.Computers.Add(_chosen);
        return (new() { Command = "settings", Settings = x.Settings }, "");
    }

    protected override bool Shows(Response a) { RemoteWindow.Open(_chosen); return false; }
}
