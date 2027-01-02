using System.Collections.ObjectModel;
using System.Diagnostics;
using AgentTray.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Material.Icons;
using Material.Icons.Avalonia;

namespace AgentTray.Window;

public sealed partial class MainWindow : Avalonia.Controls.Window
{
    private readonly ObservableCollection<Row> _rows = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private StateView? _state;
    private string? _group; // null: everything; empty: without a group
    private string? _agent;
    private string _activityStamp = "", _sectionStamp = "";
    private bool _asking;
    private readonly DispatcherTimer _toast = new() { Interval = TimeSpan.FromSeconds(4) };
    private TaskCompletionSource<string>? _dialog;

    public MainWindow() : this(null, null) { } // for the XAML tools

    public MainWindow(StateView? state, string? argument)
    {
        InitializeComponent();
        Cards.ItemsSource = _rows;
        Apply(state);
        _timer.Tick += async (_, _) => await Refresh();
        _timer.Start();
        _toast.Tick += (_, _) => { _toast.Stop(); Toast.IsVisible = false; };
        // Before the text box, which would add a line.
        Ask.AddHandler(KeyDownEvent, AskKey, RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => { foreach (var r in _rows) r.Update(r.V); };
        SizeChanged += (_, e) => Fit(e.NewSize);
        Opened += async (_, _) => { FitScreen(); Sections.Focus(); await Asked(argument); };
        Closed += (_, _) => _timer.Stop();
    }

    private void Fit(Size s)
    {
        All.Classes.Set("narrow", s.Width < 900);
        All.Classes.Set("tiny", s.Width < 560);
        All.Classes.Set("low", s.Height < 420);
    }

    /// <summary>Never larger than the screen, which on a phone by remote access is small.</summary>
    private void FitScreen()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var (area, scale) = (screen.WorkingArea, DesktopScaling);
        var frame = FrameSize is { } f ? new Size(Math.Max(0, f.Width - ClientSize.Width), Math.Max(0, f.Height - ClientSize.Height)) : default;
        var (width, height) = (area.Width / scale - frame.Width, area.Height / scale - frame.Height);
        if (width < 100 || height < 100 || Width <= width && Height <= height && Position.X >= area.X && Position.Y >= area.Y) return;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, width), Math.Min(MinHeight, height));
        (Width, Height) = (Math.Min(Width, width), Math.Min(Height, height));
        Position = new(area.X + (int)Math.Max(0, (area.Width - (Width + frame.Width) * scale) / 2), area.Y + (int)Math.Max(0, (area.Height - (Height + frame.Height) * scale) / 2));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // Nobody sees a minimized window: stop asking.
        if (e.Property == WindowStateProperty) _timer.IsEnabled = WindowState != WindowState.Minimized;
    }

    /// <summary>The icon was clicked again while this window was open.</summary>
    public async void Wake(string argument)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        await Asked(argument);
    }

    private async Task Asked(string? argument)
    {
        if (argument == "--new-terminal") await Dialog(new TerminalDialog(_state, _group));
        if (argument == "--computers") await Dialog(new ComputersDialog(_state));
        if (argument == "--quotas") await Dialog(new QuotasDialog(_state));
        if (argument == "--new-agent") await Dialog(new AgentDialog(_state, null, _group));
    }

    // ---------------------------------------------------------------- state

    private async Task Refresh()
    {
        if (_asking) return;
        _asking = true;
        try
        {
            Apply((await Channel.Send(new() { Command = "state" }, 1000)).State);
            if (_agent is not null) await LoadAgent();
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { Apply(null); }
        finally { _asking = false; }
    }

    private void Apply(StateView? s)
    {
        var problem = s is null ? Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.") : s.InboxProblem;
        Problem.IsVisible = problem.Length > 0;
        ProblemText.Text = problem;
        ProblemAction.IsVisible = s is null;
        NewButton.IsEnabled = AddGroup.IsEnabled = WallsButton.IsEnabled = s is not null;
        if (s is null) return;
        _state = s;
        RoutesButton.IsVisible = s.Settings.CourierFolder.Length > 0;
        FillSections();
        FillCards();
    }

    private void FillSections()
    {
        int Count(string g) => _state!.Items.Count(i => i.Group == g);
        var l = new List<Section> { new(null, Texts.T("Everything", "Tudo"), Brushes.Transparent, _state!.Items.Count, MaterialIconKind.ViewDashboardOutline) };
        l.AddRange(_state.Settings.Groups.Select(g => new Section(g.Name, g.Name, Row.Paint(g.Color), Count(g.Name), MaterialIconKind.FolderOutline)));
        if (_state.Settings.Groups.Count > 0 && Count("") > 0) l.Add(new("", Texts.T("No group", "Sem grupo"), Brushes.Transparent, Count(""), MaterialIconKind.FolderQuestionOutline));
        var stamp = string.Join('|', l.Select(x => $"{x.Group}{x.Count}{x.Dot}"));
        if (stamp == _sectionStamp) return;
        _sectionStamp = stamp;
        Sections.ItemsSource = l;
        Sections.SelectedItem = l.FirstOrDefault(x => x.Group == _group) ?? l[0];
    }

    private void FillCards()
    {
        if (_state is null) return;
        var q = (Search.Text ?? "").Trim();
        var items = _state.Items.Where(i => (_group is null || i.Group == _group) && (q.Length == 0 || $"{i.Name} {i.Folder} {i.Cli} {i.Group}".Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(i => i.Kind != "agent").ThenBy(i => Texts.Ended(i.Status)).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        for (var n = 0; n < items.Count; n++)
        {
            var key = items[n].Kind + items[n].Id;
            var at = n;
            while (at < _rows.Count && _rows[at].Key != key) at++;
            if (at == _rows.Count) _rows.Insert(n, new Row(items[n]));
            else { if (at != n) _rows.Move(at, n); _rows[n].Update(items[n]); }
        }
        while (_rows.Count > items.Count) _rows.RemoveAt(_rows.Count - 1);
        Empty.IsVisible = items.Count == 0;
        var group = _state.Settings.Groups.FirstOrDefault(g => g.Name == _group);
        Heading.Text = group?.Name ?? (_group is null ? Texts.T("Everything", "Tudo") : Texts.T("No group", "Sem grupo"));
        Summary.Text = $"{items.Count(i => i.Status != "off" && !Texts.Ended(i.Status))} {Texts.T("open", "abertas")} · {items.Count(i => i.Status == "working")} {Texts.T("working", "trabalhando")}";
        HideAll.IsVisible = _state.Items.Any(i => i is { Kind: "terminal", CanHide: true, Visible: true });
        GroupEdit.IsVisible = group is not null;
        GroupBrowser.IsVisible = group?.Browser is { Enabled: true };
    }

    private void SectionChanged(object? s, SelectionChangedEventArgs e) { if (Sections.SelectedItem is Section x) { _group = x.Group; FillCards(); } }
    private void SearchChanged(object? s, TextChangedEventArgs e) => FillCards();

    // ---------------------------------------------------------------- actions

    private async Task<Response?> Send(Request r, string? done = null)
    {
        try
        {
            var a = await Channel.Send(r);
            if (!a.Ok) Say(a.Error ?? "error"); else if (done is not null) Say(done);
            await Refresh();
            return a.Ok ? a : null;
        }
        catch (Exception e) when (e is TimeoutException or IOException) { Apply(null); return null; }
    }

    private void Say(string text) { (ToastText.Text, Toast.IsVisible) = (text, true); _toast.Stop(); _toast.Start(); }
    private async void HideEverything(object? s, RoutedEventArgs e) => await Send(new() { Command = "hide-all" });
    private static Row RowOf(object? sender) => (Row)((Control)sender!).DataContext!;

    private async void MainAction(object? s, RoutedEventArgs e) => await Act(RowOf(s));
    private Task Act(Row r) => Send(new() { Command = r.IsWindowOpen ? "hide" : "show", Id = r.V.Id });
    private async void CardDoubleClick(object? s, TappedEventArgs e)
    {
        // Not on a button of the card, which already did its own thing.
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) is not null) return;
        if (Cards.SelectedItem is Row { IsAgent: false } r) await Send(new() { Command = "show", Id = r.V.Id });
    }
    private async void CardKey(object? s, KeyEventArgs e) { if (e.Key == Key.Enter && Cards.SelectedItem is Row r && e.Source is ListBoxItem) await Act(r); }
    private async void OpenRowBrowser(object? s, RoutedEventArgs e) => await Send(new() { Command = "browser", Id = RowOf(s).V.Id });
    private async void OpenGroupBrowser(object? s, RoutedEventArgs e) => await Send(new() { Command = "browser", Id = "group:" + _group });
    private async void SaveRow(object? s, RoutedEventArgs e) => await Dialog(new SessionDialog(_state, RowOf(s).V));

    private void RowMenu(object? s, RoutedEventArgs e)
    {
        var r = RowOf(s);
        var m = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Item(string text, MaterialIconKind icon, Func<Task> f) { var i = new MenuItem { Header = text, Icon = new MaterialIcon { Kind = icon } }; i.Click += async (_, _) => await f(); m.Items.Add(i); }
        if (r.IsAgent)
        {
            Item(Texts.T("Edit", "Editar"), MaterialIconKind.PencilOutline, () => EditAgent(r.V.Id));
            if (r.V.HasBrowser) Item(Texts.T("Open its browser", "Abrir o navegador dele"), MaterialIconKind.Web, () => Send(new() { Command = "browser", Id = r.V.Id }));
            if (r.V.HasBrowser) Item(Texts.T("Close its browser", "Fechar o navegador dele"), MaterialIconKind.Close, () => Send(new() { Command = "close-browser", Id = r.V.Id }, Texts.T("Closed. The logins are kept.", "Fechado. Os logins continuam guardados.")));
            Item(Texts.T("Rules and skills folder", "Pasta de regras e skills"), MaterialIconKind.FolderOutline, () => { OpenFolder(r.V.Folder); return Task.CompletedTask; });
            Item(Texts.T("What it does by itself", "O que faz sozinho"), MaterialIconKind.ClockOutline, () => Dialog(new RoutinesDialog(_state, r.V)));
            Item(Texts.T("Start a new conversation", "Começar outra conversa"), MaterialIconKind.MessagePlusOutline, () => Send(new() { Command = "new-conversation", Id = r.V.Id }, Texts.T("The next request starts from scratch.", "O próximo pedido começa do zero.")));
            Item(Texts.T("Stop", "Parar"), MaterialIconKind.StopCircleOutline, () => Send(new() { Command = "stop", Id = r.V.Id }));
        }
        else
        {
            Item(r.V.Saved ? Texts.T("Edit", "Editar") : Texts.T("Keep in Agent Tray", "Guardar no Agent Tray"), MaterialIconKind.PencilOutline, () => Dialog(new SessionDialog(_state, r.V)));
            if (r.V.HasBrowser) Item(Texts.T("Open its browser", "Abrir o navegador dele"), MaterialIconKind.Web, () => Send(new() { Command = "browser", Id = r.V.Id }));
            if (r.V.Host is null) Item(Texts.T("Open folder", "Abrir a pasta"), MaterialIconKind.FolderOutline, () => { OpenFolder(r.V.Folder); return Task.CompletedTask; });
            if (r.V is { Saved: true, Host: null, Cli: not Cli.Shell }) Item(Texts.T("What it does by itself", "O que faz sozinho"), MaterialIconKind.ClockOutline, () => Dialog(new RoutinesDialog(_state, r.V)));
            if (r.V.Status == "working") Item(Texts.T("Stop", "Parar"), MaterialIconKind.StopCircleOutline, () => Send(new() { Command = "stop", Id = r.V.Id }));
            if (r.V.Managed) Item(Texts.T("Close the terminal", "Fechar o terminal"), MaterialIconKind.Close, () => Send(new() { Command = "close", Id = r.V.Id }));
            if (r.V.Saved) Item(Texts.T("Remove from Agent Tray", "Tirar do Agent Tray"), MaterialIconKind.PinOffOutline, () => Send(new() { Command = "forget", Id = r.V.Id }, Texts.T("Removed. The conversation itself is kept.", "Removida. A conversa continua guardada.")));
        }
        m.ShowAt((Control)s!);
    }

    private static void OpenFolder(string f) { if (Directory.Exists(f)) Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsLinux() ? "xdg-open" : "explorer.exe") { ArgumentList = { f } })?.Dispose(); }

    // ---------------------------------------------------------------- the agent panel

    private async void CardSelected(object? s, SelectionChangedEventArgs e)
    {
        if (Cards.SelectedItem is not Row { IsAgent: true } r) { ClosePanel(s, e); return; }
        if (_agent == r.V.Id) return;
        (_agent, _activityStamp) = (r.V.Id, "");
        Side.IsVisible = true;
        try { await LoadAgent(); } catch (Exception x) when (x is TimeoutException or IOException) { Apply(null); }
    }

    private async Task LoadAgent()
    {
        var id = _agent;
        var a = await Channel.Send(new() { Command = "agent", Id = id });
        if (!a.Ok || id != _agent) return;
        PanelName.Text = a.Agent!.Name;
        StopButton.IsEnabled = _state?.Items.Any(i => i.Id == id && i.Status == "working") == true;
        var stamp = $"{id}{a.Activity!.Count}{a.Activity.LastOrDefault()?.At}";
        if (stamp == _activityStamp) return;
        _activityStamp = stamp;
        ActivityList.ItemsSource = a.Activity.Select(x => new Line(x)).ToList();
        Dispatcher.UIThread.Post(ActivityScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void ClosePanel(object? s, RoutedEventArgs e) { _agent = null; Side.IsVisible = false; if (Cards.SelectedItem is Row { IsAgent: true }) Cards.SelectedItem = null; }
    private async void EditSelectedAgent(object? s, RoutedEventArgs e) => await EditAgent(_agent!);
    private void OpenAgentFolder(object? s, RoutedEventArgs e) => OpenFolder(_state?.Items.FirstOrDefault(i => i.Kind == "agent" && i.Id == _agent)?.Folder ?? "");
    private async void StopAgent(object? s, RoutedEventArgs e) => await Send(new() { Command = "stop", Id = _agent });
    private async void SendAsk(object? s, RoutedEventArgs e)
    {
        var text = (Ask.Text ?? "").Trim();
        if (text.Length == 0 || _agent is null) return;
        if (await Send(new() { Command = "ask", Id = _agent, Text = text }) is not null) Ask.Clear();
    }
    private void AskKey(object? s, KeyEventArgs e) { if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; SendAsk(s, e); } }

    // ---------------------------------------------------------------- dialogs

    internal async Task Dialog(FormDialog d)
    {
        if (_state is null || _dialog is not null) return;
        var before = FocusManager?.GetFocusedElement();
        d.Send = r => Channel.Send(r);
        _dialog = new();
        d.Done = x => _dialog?.TrySetResult(x);
        Sheet.Child = d;
        Host.IsVisible = true;
        d.FocusFirst();
        try { if (await _dialog.Task is { Length: > 0 } done) Say(done); }
        finally { (_dialog, Sheet.Child, Host.IsVisible) = (null, null, false); before?.Focus(); }
        await Refresh();
    }

    private async Task EditAgent(string id)
    {
        if (await Send(new() { Command = "agent", Id = id }) is { Agent: { } a } r) await Dialog(new AgentDialog(_state, a, null, id, r.Text));
    }

    private async void NewTerminal(object? s, RoutedEventArgs e) => await Dialog(new TerminalDialog(_state, _group));
    private async void NewAgent(object? s, RoutedEventArgs e) => await Dialog(new AgentDialog(_state, null, _group));
    private async void OpenRecent(object? s, RoutedEventArgs e) { if (await Send(new() { Command = "recent" }) is { Recent: { } r }) await Dialog(new RecentDialog(_state, r, _group)); }
    private async void NewGroup(object? s, RoutedEventArgs e) => await Dialog(new GroupDialog(_state, null));
    private async void EditGroup(object? s, RoutedEventArgs e) => await Dialog(new GroupDialog(_state, _group));
    private async void OpenRoutes(object? s, RoutedEventArgs e) { if (await Send(new() { Command = "conversations" }) is { Conversations: { } c }) await Dialog(new RoutesDialog(_state, c)); }
    private async void OpenComputers(object? s, RoutedEventArgs e) => await Dialog(new ComputersDialog(_state));
    private async void OpenPanel(object? s, RoutedEventArgs e) { if (await Send(new() { Command = "web-start" }) is { Web: { } w }) Desktop.Browse(RemotePanel.Link(w.Port, w.Code)); }
    private async void OpenQuotas(object? s, RoutedEventArgs e) => await Dialog(new QuotasDialog(_state));
    private async void OpenAccounts(object? s, RoutedEventArgs e) => await Dialog(new AccountsDialog(_state));
    private async void OpenWalls(object? s, RoutedEventArgs e) => await Dialog(new WallsDialog(_state, _group));
    private async void OpenSettings(object? s, RoutedEventArgs e) => await Dialog(new SettingsDialog(_state));

    private async void StartResident(object? s, RoutedEventArgs e)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "AgentTray" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        if (File.Exists(exe)) Process.Start(exe, "--quiet")?.Dispose();
        await Task.Delay(1200);
        await Refresh();
    }
}
