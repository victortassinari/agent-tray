using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentTray.Core;
using MaterialDesignThemes.Wpf;

namespace AgentTray.Window;

public partial class MainWindow
{
    private readonly ObservableCollection<Row> _rows = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private StateView? _state;
    private string? _group; // null: everything; empty: without a group
    private string? _agent;
    private string _activityStamp = "", _sectionStamp = "";
    private bool _asking;

    public MainWindow(StateView? state, string? argument)
    {
        InitializeComponent();
        Cards.ItemsSource = _rows;
        Apply(state);
        _timer.Tick += async (_, _) => await Refresh();
        _timer.Start();
        // Nobody sees a minimized window: stop asking.
        StateChanged += (_, _) => _timer.IsEnabled = WindowState != WindowState.Minimized;
        Loaded += async (_, _) =>
        {
            Sections.Focus();
            if (argument == "--new-terminal") await Dialog(new TerminalDialog(_state, _group));
            if (argument == "--new-agent") await Dialog(new AgentDialog(_state, null, _group));
        };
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
        Problem.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProblemText.Text = problem;
        ProblemAction.Visibility = s is null ? Visibility.Visible : Visibility.Collapsed;
        NewButton.IsEnabled = AddGroup.IsEnabled = s is not null;
        if (s is null) return;
        _state = s;
        FillSections();
        FillCards();
    }

    private void FillSections()
    {
        int Count(string g) => _state!.Items.Count(i => i.Group == g);
        var l = new List<Section> { new(null, Texts.T("Everything", "Tudo"), Brushes.Transparent, _state!.Items.Count, PackIconKind.ViewDashboardOutline) };
        l.AddRange(_state.Settings.Groups.Select(g => new Section(g.Name, g.Name, Row.Paint(g.Color), Count(g.Name), PackIconKind.FolderOutline)));
        if (_state.Settings.Groups.Count > 0 && Count("") > 0) l.Add(new("", Texts.T("No group", "Sem grupo"), Brushes.Transparent, Count(""), PackIconKind.FolderQuestionOutline));
        var stamp = string.Join('|', l.Select(x => $"{x.Group}{x.Count}{x.Dot}"));
        if (stamp == _sectionStamp) return;
        _sectionStamp = stamp;
        Sections.ItemsSource = l;
        Sections.SelectedItem = l.FirstOrDefault(x => x.Group == _group) ?? l[0];
    }

    private void FillCards()
    {
        if (_state is null) return;
        var q = Search.Text.Trim();
        var items = _state.Items.Where(i => (_group is null || i.Group == _group) && (q.Length == 0 || $"{i.Name} {i.Folder} {i.Cli} {i.Group}".Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(i => i.Kind != "agent").ThenBy(i => i.Status == "closed").ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        for (var n = 0; n < items.Count; n++)
        {
            var key = items[n].Kind + items[n].Id;
            var at = n;
            while (at < _rows.Count && _rows[at].Key != key) at++;
            if (at == _rows.Count) _rows.Insert(n, new Row(items[n]));
            else { if (at != n) _rows.Move(at, n); _rows[n].Update(items[n]); }
        }
        while (_rows.Count > items.Count) _rows.RemoveAt(_rows.Count - 1);
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var group = _state.Settings.Groups.FirstOrDefault(g => g.Name == _group);
        Heading.Text = group?.Name ?? (_group is null ? Texts.T("Everything", "Tudo") : Texts.T("No group", "Sem grupo"));
        Summary.Text = $"{items.Count(i => i.Status is not ("closed" or "off"))} {Texts.T("open", "abertas")} · {items.Count(i => i.Status == "working")} {Texts.T("working", "trabalhando")}";
        GroupEdit.Visibility = group is null ? Visibility.Collapsed : Visibility.Visible;
        GroupBrowser.Visibility = group?.Browser is { Enabled: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SectionChanged(object s, SelectionChangedEventArgs e) { if (Sections.SelectedItem is Section x) { _group = x.Group; FillCards(); } }
    private void SearchChanged(object s, TextChangedEventArgs e) => FillCards();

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

    private void Say(string text) => Snack.MessageQueue?.Enqueue(text, null, null, null, false, true, TimeSpan.FromSeconds(4));
    private static Row RowOf(object sender) => (Row)((FrameworkElement)sender).DataContext;

    private async void MainAction(object s, RoutedEventArgs e) => await Act(RowOf(s));
    private Task Act(Row r) => Send(new() { Command = r.IsWindowOpen ? "hide" : "show", Id = r.V.Id });
    private async void CardDoubleClick(object s, MouseButtonEventArgs e)
    {
        // Not on a button of the card, which already did its own thing.
        for (var x = e.OriginalSource as DependencyObject; x is not null; x = x is Visual ? VisualTreeHelper.GetParent(x) : null) if (x is Button) return;
        if (Cards.SelectedItem is Row { IsAgent: false } r) await Send(new() { Command = "show", Id = r.V.Id });
    }
    private async void CardKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter && Cards.SelectedItem is Row r && e.OriginalSource is ListBoxItem) await Act(r); }
    private async void OpenRowBrowser(object s, RoutedEventArgs e) => await Send(new() { Command = "browser", Id = RowOf(s).V.Id });
    private async void OpenGroupBrowser(object s, RoutedEventArgs e) => await Send(new() { Command = "browser", Id = "group:" + _group });
    private async void SaveRow(object s, RoutedEventArgs e) => await Dialog(new SessionDialog(_state, RowOf(s).V));

    private void RowMenu(object s, RoutedEventArgs e)
    {
        var r = RowOf(s);
        var m = new ContextMenu { PlacementTarget = (UIElement)s };
        void Item(string text, PackIconKind icon, Func<Task> f) { var i = new MenuItem { Header = text, Icon = new PackIcon { Kind = icon } }; i.Click += async (_, _) => await f(); m.Items.Add(i); }
        if (r.IsAgent)
        {
            Item(Texts.T("Edit", "Editar"), PackIconKind.PencilOutline, () => EditAgent(r.V.Id));
            Item(Texts.T("Rules and skills folder", "Pasta de regras e skills"), PackIconKind.FolderOutline, () => { OpenFolder(r.V.Folder); return Task.CompletedTask; });
            Item(Texts.T("Start a new conversation", "Começar outra conversa"), PackIconKind.MessagePlusOutline, () => Send(new() { Command = "new-conversation", Id = r.V.Id }, Texts.T("The next request starts from scratch.", "O próximo pedido começa do zero.")));
            Item(Texts.T("Stop", "Parar"), PackIconKind.StopCircleOutline, () => Send(new() { Command = "stop", Id = r.V.Id }));
        }
        else
        {
            Item(r.V.Saved ? Texts.T("Edit", "Editar") : Texts.T("Keep in Agent Tray", "Guardar no Agent Tray"), PackIconKind.PencilOutline, () => Dialog(new SessionDialog(_state, r.V)));
            Item(Texts.T("Open folder", "Abrir a pasta"), PackIconKind.FolderOutline, () => { OpenFolder(r.V.Folder); return Task.CompletedTask; });
            if (r.V.Managed) Item(Texts.T("Close the terminal", "Fechar o terminal"), PackIconKind.Close, () => Send(new() { Command = "close", Id = r.V.Id }));
            if (r.V.Saved) Item(Texts.T("Remove from Agent Tray", "Tirar do Agent Tray"), PackIconKind.PinOffOutline, () => Send(new() { Command = "forget", Id = r.V.Id }, Texts.T("Removed. The conversation itself is kept.", "Removida. A conversa continua guardada.")));
        }
        m.IsOpen = true;
    }

    private static void OpenFolder(string f) { if (Directory.Exists(f)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { f } })?.Dispose(); }

    // ---------------------------------------------------------------- the agent panel

    private async void CardSelected(object s, SelectionChangedEventArgs e)
    {
        if (Cards.SelectedItem is not Row { IsAgent: true } r) { ClosePanel(s, e); return; }
        if (_agent == r.V.Id) return;
        (_agent, _activityStamp) = (r.V.Id, "");
        Panel.Visibility = Visibility.Visible;
        Search.Width = 150;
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
        ActivityScroll.ScrollToEnd();
    }

    private void ClosePanel(object s, RoutedEventArgs e) { _agent = null; Panel.Visibility = Visibility.Collapsed; Search.Width = 230; if (Cards.SelectedItem is Row { IsAgent: true }) Cards.SelectedItem = null; }
    private async void EditSelectedAgent(object s, RoutedEventArgs e) => await EditAgent(_agent!);
    private void OpenAgentFolder(object s, RoutedEventArgs e) => OpenFolder(_state?.Items.FirstOrDefault(i => i.Kind == "agent" && i.Id == _agent)?.Folder ?? "");
    private async void StopAgent(object s, RoutedEventArgs e) => await Send(new() { Command = "stop", Id = _agent });
    private async void SendAsk(object s, RoutedEventArgs e)
    {
        var text = Ask.Text.Trim();
        if (text.Length == 0 || _agent is null) return;
        if (await Send(new() { Command = "ask", Id = _agent, Text = text }) is not null) Ask.Clear();
    }
    private void AskKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; SendAsk(s, e); } }

    // ---------------------------------------------------------------- dialogs

    private async Task Dialog(FormDialog d)
    {
        if (_state is null || Host.IsOpen) return;
        d.Send = r => Channel.Send(r);
        if (await Host.ShowDialog(d) is string done && done.Length > 0) Say(done);
        await Refresh();
    }

    private async Task EditAgent(string id)
    {
        if (await Send(new() { Command = "agent", Id = id }) is { Agent: { } a }) await Dialog(new AgentDialog(_state, a, null, id));
    }

    private void OpenNewMenu(object s, RoutedEventArgs e) { NewButton.ContextMenu!.PlacementTarget = NewButton; NewButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; NewButton.ContextMenu.IsOpen = true; }
    private async void NewTerminal(object s, RoutedEventArgs e) => await Dialog(new TerminalDialog(_state, _group));
    private async void NewAgent(object s, RoutedEventArgs e) => await Dialog(new AgentDialog(_state, null, _group));
    private async void OpenRecent(object s, RoutedEventArgs e) { if (await Send(new() { Command = "recent" }) is { Recent: { } r }) await Dialog(new RecentDialog(_state, r, _group)); }
    private async void NewGroup(object s, RoutedEventArgs e) => await Dialog(new GroupDialog(_state, null));
    private async void EditGroup(object s, RoutedEventArgs e) => await Dialog(new GroupDialog(_state, _group));
    private async void OpenSettings(object s, RoutedEventArgs e) => await Dialog(new SettingsDialog(_state));

    private async void StartResident(object s, RoutedEventArgs e)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "AgentTray.exe");
        if (File.Exists(exe)) Process.Start(exe, "--quiet")?.Dispose();
        await Task.Delay(1200);
        await Refresh();
    }
}
