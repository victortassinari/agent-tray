using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentTray.Core;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;

namespace AgentTray.Window;

/// <summary>A dialog made of a title, fields and two buttons. It only closes when the resident accepts; otherwise it shows why.</summary>
public abstract class FormDialog : UserControl
{
    private readonly StackPanel _fields = new();
    private readonly TextBlock _error = new() { Foreground = Row.Paint("#FF5252"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _ok;
    public Func<Request, Task<Response>> Send { get; set; } = null!;
    protected StateView State { get; }

    protected FormDialog(StateView? state, string title, string ok, double width = 480)
    {
        State = state ?? new();
        Width = width;
        _ok = new Button { Content = ok, IsDefault = true, Margin = new(8, 0, 0, 0), MinWidth = 96 };
        ButtonAssist.SetCornerRadius(_ok, new(20));
        _ok.Click += async (_, _) => await Accept();
        var cancel = new Button { Content = Texts.T("Cancel", "Cancelar"), IsCancel = true, Style = Look("MaterialDesignFlatButton") };
        cancel.Click += (_, _) => DialogHost.CloseDialogCommand.Execute("", this);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);
        var all = new DockPanel { Margin = new(26, 24, 26, 20) };
        void Dock(UIElement e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Dock(new TextBlock { Text = title, Style = Look("Title") }, System.Windows.Controls.Dock.Top);
        Dock(buttons, System.Windows.Controls.Dock.Bottom);
        Dock(_error, System.Windows.Controls.Dock.Bottom);
        all.Children.Add(new ScrollViewer { Content = _fields, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(0, 6, 10, 0) });
        Content = all;
    }

    protected abstract Task<(Request Request, string Done)> Build();

    protected async Task Accept()
    {
        _ok.IsEnabled = false;
        try
        {
            var (request, done) = await Build();
            var a = await Send(request);
            if (a.Ok) { DialogHost.CloseDialogCommand.Execute(done, this); return; }
            Fail(a.Error ?? "error");
        }
        catch (Exception e) when (e is ArgumentException or TimeoutException or IOException) { Fail(e is TimeoutException ? Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.") : e.Message); }
        finally { _ok.IsEnabled = true; }
    }

    private void Fail(string text) { _error.Text = text; _error.Visibility = Visibility.Visible; }

    // ---------------------------------------------------------------- fields

    protected static Style Look(string key) => (Style)Application.Current.FindResource(key);
    protected T Put<T>(T e) where T : UIElement { _fields.Children.Add(e); return e; }

    protected TextBox Text(string label, string? value, string? helper = null, bool lines = false)
    {
        var t = new TextBox { Text = value ?? "", Style = Look("Field"), AcceptsReturn = lines, TextWrapping = lines ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = lines ? 110 : double.PositiveInfinity };
        HintAssist.SetHint(t, label);
        if (helper is not null) { HintAssist.SetHelperText(t, helper); t.Margin = new(0, 0, 0, 24); }
        return Put(t);
    }

    protected TextBox FolderField(string label, string? value)
    {
        var t = new TextBox { Text = value ?? "", Style = Look("Field") };
        HintAssist.SetHint(t, label);
        var b = new Button { Style = Look("Small"), Content = new PackIcon { Kind = PackIconKind.FolderSearchOutline, Width = 20, Height = 20 }, Margin = new(6, 0, 0, 12), ToolTip = Texts.T("Choose", "Escolher") };
        b.Click += (_, _) => { var d = new OpenFolderDialog { InitialDirectory = Directory.Exists(t.Text) ? t.Text : "" }; if (d.ShowDialog() == true) t.Text = d.FolderName; };
        var p = new DockPanel();
        DockPanel.SetDock(b, Dock.Right);
        p.Children.Add(b);
        p.Children.Add(t);
        Put(p);
        return t;
    }

    protected sealed record Choice(string Value, string Label) { public override string ToString() => Label; }

    protected ComboBox Pick(string label, IEnumerable<Choice> choices, string? value, bool free = false)
    {
        var l = choices.ToList();
        var c = new ComboBox { ItemsSource = l, Style = Look("Pick"), IsEditable = free };
        HintAssist.SetHint(c, label);
        c.SelectedItem = l.FirstOrDefault(x => x.Value == value) ?? (free ? null : l.FirstOrDefault());
        if (free && c.SelectedItem is null) c.Text = value ?? "";
        return Put(c);
    }

    protected static string ValueOf(ComboBox c) => c.IsEditable && (c.SelectedItem as Choice)?.Label != c.Text ? c.Text.Trim() : (c.SelectedItem as Choice)?.Value ?? "";

    protected CheckBox Check(string label, bool value) => Put(new CheckBox { Content = label, IsChecked = value, Margin = new(2, 2, 0, 10) });
    protected void Heading(string text) => Put(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(2, 10, 0, 10) });
    protected TextBlock Note(string text) => Put(new TextBlock { Text = text, Opacity = 0.68, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(2, 0, 0, 14) });

    protected ComboBox GroupPick(string? value) => Pick(Texts.T("Group", "Grupo"), State.Settings.Groups.Select(g => new Choice(g.Name, g.Name)).Prepend(new("", Texts.T("Automatic, by folder", "Automático, pela pasta"))), value ?? "");
    protected ComboBox CliPick(string? value) => Pick("CLI", (State.Clis.Count > 0 ? State.Clis : ["claude"]).Union(value is null ? [] : [value]).Select(c => new Choice(c, Row.CliLabel(c))), value ?? "claude");

    protected ComboBox ModelPick(ComboBox cli, string? value)
    {
        IEnumerable<Choice> For(string c) => (c == "claude" ? new[] { "opus", "sonnet", "haiku", "fable" } : []).Select(m => new Choice(m, m)).Prepend(new("", Texts.T("Default of the CLI", "Padrão do CLI")));
        var m = Pick(Texts.T("Model", "Modelo"), For(ValueOf(cli)), value ?? "", true);
        cli.SelectionChanged += (_, _) => { m.ItemsSource = For(ValueOf(cli)).ToList(); m.SelectedIndex = 0; };
        return m;
    }

    protected ComboBox PermissionPick(string? value) => Pick(Texts.T("Permission", "Permissão"), [
        new(Permissions.Safe, Texts.T("Safe: asks, or refuses when nobody is there", "Segura: pergunta, ou recusa quando não há ninguém")),
        new(Permissions.Auto, Texts.T("Automatic: the CLI's reviewer decides", "Automática: o revisor do CLI decide")),
        new(Permissions.Full, Texts.T("Full: does everything without asking", "Total: faz tudo sem perguntar"))], value ?? Permissions.Safe);

    protected static string? OrNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class TerminalDialog : FormDialog
{
    private readonly TextBox _folder, _name;
    private readonly ComboBox _cli, _model, _permission, _group;
    private readonly CheckBox _startup, _hidden;

    public TerminalDialog(StateView? s, string? group) : base(s, Texts.T("New terminal", "Novo terminal"), Texts.T("Open", "Abrir"))
    {
        _folder = FolderField(Texts.T("Folder", "Pasta"), State.Settings.Groups.FirstOrDefault(g => g.Name == group)?.Folders.FirstOrDefault());
        _name = Text(Texts.T("Name", "Nome"), "", Texts.T("Empty: the name of the folder", "Vazio: o nome da pasta"));
        _cli = CliPick(null);
        _model = ModelPick(_cli, null);
        _permission = PermissionPick(null);
        _group = GroupPick(group);
        _startup = Check(Texts.T("Open whenever the computer starts", "Abrir sempre que o computador ligar"), false);
        _hidden = Check(Texts.T("Start hidden", "Começar escondido"), false);
    }

    protected override Task<(Request, string)> Build()
    {
        if (!Directory.Exists(_folder.Text)) throw new ArgumentException(Texts.T("Choose a folder that exists.", "Escolha uma pasta que exista."));
        return Task.FromResult((new Request
        {
            Command = "open", Flag = _hidden.IsChecked == true,
            Session = new() { Folder = _folder.Text, Name = _name.Text.Trim(), Cli = ValueOf(_cli), Model = OrNull(ValueOf(_model)), Permission = ValueOf(_permission), Group = ValueOf(_group), OpenAtStartup = _startup.IsChecked == true },
        }, ""));
    }
}

public sealed class SessionDialog : FormDialog
{
    private readonly ItemView _item;
    private readonly TextBox _name;
    private readonly ComboBox _group;
    private readonly CheckBox _startup;

    public SessionDialog(StateView? s, ItemView item) : base(s, item.Saved ? Texts.T("Edit terminal", "Editar terminal") : Texts.T("Keep in Agent Tray", "Guardar no Agent Tray"), Texts.T("Save", "Salvar"))
    {
        _item = item;
        _name = Text(Texts.T("Name", "Nome"), item.Name);
        _group = GroupPick(item.Group);
        _startup = Check(Texts.T("Open whenever the computer starts", "Abrir sempre que o computador ligar"), item.OpenAtStartup);
        if (!item.Saved) Note(Texts.T("It was opened in another window. When you reopen it from here, it can also be hidden.", "Ela foi aberta em outra janela. Quando você a reabrir por aqui, também dará para escondê-la."));
    }

    protected override Task<(Request, string)> Build() => Task.FromResult((new Request
    {
        Command = "save", Id = _item.Id, Session = new() { Name = _name.Text.Trim(), Group = ValueOf(_group), OpenAtStartup = _startup.IsChecked == true, Model = _item.Model, Permission = "" },
    }, Texts.T("Saved", "Salvo")));
}

public sealed class AgentDialog : FormDialog
{
    private readonly string? _id;
    private readonly AgentConfig _a;
    private readonly TextBox _name, _description, _port, _conversation, _project, _mcp;
    private readonly ComboBox _cli, _model, _effort, _permission, _group;
    private readonly CheckBox _enabled, _browser;

    public AgentDialog(StateView? s, AgentConfig? a, string? group, string? id = null) : base(s, a is null ? Texts.T("New agent", "Novo agente") : Texts.T("Edit agent", "Editar agente"), a is null ? Texts.T("Create", "Criar") : Texts.T("Save", "Salvar"), 520)
    {
        (_id, _a) = (id, a ?? new() { Permission = Permissions.Auto });
        _name = Text(Texts.T("Name", "Nome"), _a.Name);
        _description = Text(Texts.T("What it does", "O que ele faz"), _a.Description, null, true);
        _cli = CliPick(a?.Cli);
        _model = ModelPick(_cli, _a.Model);
        _effort = Pick(Texts.T("Reasoning effort", "Esforço de raciocínio"), new[] { "low", "medium", "high" }.Select(x => new Choice(x, x)).Prepend(new("", Texts.T("Default of the CLI", "Padrão do CLI"))), _a.Effort ?? "", true);
        _permission = PermissionPick(_a.Permission);
        _group = GroupPick(a?.Group ?? group);
        _enabled = Check(Texts.T("On", "Ligado"), _a.Enabled);
        Heading("WhatsApp");
        Note(Texts.T("Optional. Alias and project of a conversation in whatsapp-agent-courier. Whoever writes there wakes the agent.", "Opcional. Apelido e projeto de uma conversa do whatsapp-agent-courier. Quem escrever lá acorda o agente."));
        _conversation = Text(Texts.T("Conversation", "Conversa"), _a.Inbox?.Conversation);
        _project = Text(Texts.T("Project", "Projeto"), _a.Inbox?.Project);
        Heading(Texts.T("Browser", "Navegador"));
        _browser = Check(Texts.T("A browser of its own, with separate logins", "Um navegador só dele, com logins separados"), _a.Browser is { Enabled: true });
        _port = Text(Texts.T("Control port", "Porta de controle"), _a.Browser is { Port: > 0 } b ? b.Port.ToString() : "", Texts.T("Only if the agent should drive it. Any program on this computer can use this port.", "Só se o agente for dirigi-lo. Qualquer programa deste computador pode usar essa porta."));
        Heading(Texts.T("Advanced", "Avançado"));
        _mcp = Text(Texts.T("MCP file (Claude Code)", "Arquivo de MCP (Claude Code)"), _a.McpConfig, Texts.T("In the agent's folder. With it, only these servers load: fewer tokens.", "Na pasta do agente. Com ele, só esses servidores carregam: menos tokens."));
        if (a is null) Note(Texts.T("Its rules go in AGENTS.md and its skills in .claude/skills, in the folder that will be created.", "As regras dele ficam no AGENTS.md e as skills em .claude/skills, na pasta que será criada."));
    }

    protected override Task<(Request, string)> Build()
    {
        if (_name.Text.Trim().Length == 0) throw new ArgumentException(Texts.T("Give it a name.", "Dê um nome."));
        var port = 0;
        if (_port.Text.Trim().Length > 0 && (!int.TryParse(_port.Text, out port) || port is < 1024 or > 65535)) throw new ArgumentException(Texts.T("The port goes from 1024 to 65535.", "A porta vai de 1024 a 65535."));
        var inbox = _conversation.Text.Trim().Length > 0;
        if (inbox && _project.Text.Trim().Length == 0) throw new ArgumentException(Texts.T("The conversation needs its project.", "A conversa precisa do projeto dela."));
        (_a.Name, _a.Description, _a.Cli, _a.Model, _a.Effort) = (_name.Text.Trim(), _description.Text.Trim(), ValueOf(_cli), OrNull(ValueOf(_model)), OrNull(ValueOf(_effort)));
        (_a.Permission, _a.Group, _a.Enabled, _a.McpConfig) = (ValueOf(_permission), ValueOf(_group), _enabled.IsChecked == true, OrNull(_mcp.Text));
        _a.Inbox = inbox ? new() { Conversation = _conversation.Text.Trim(), Project = _project.Text.Trim() } : null;
        _a.Browser = _browser.IsChecked == true ? new() { Enabled = true, Port = port, StartPage = _a.Browser?.StartPage ?? "" } : null;
        return Task.FromResult((new Request { Command = _id is null ? "create-agent" : "save-agent", Id = _id, Agent = _a }, _id is null ? Texts.T("Agent created", "Agente criado") : Texts.T("Saved", "Salvo")));
    }
}

public sealed class GroupDialog : FormDialog
{
    private static readonly string[] Colors = ["#7C4DFF", "#2979FF", "#00B0FF", "#00BFA5", "#43A047", "#FFB300", "#FB8C00", "#F4511E", "#EC407A", "#78909C"];
    private readonly GroupConfig? _old;
    private readonly TextBox _name, _folders;
    private readonly ListBox _color;
    private readonly CheckBox _browser;
    private readonly CheckBox? _remove;

    public GroupDialog(StateView? s, string? name) : base(s, name is null ? Texts.T("New group", "Novo grupo") : Texts.T("Edit group", "Editar grupo"), Texts.T("Save", "Salvar"))
    {
        _old = State.Settings.Groups.FirstOrDefault(g => g.Name == name);
        _name = Text(Texts.T("Name", "Nome"), _old?.Name);
        _color = Put(new ListBox { Margin = new(0, 0, 0, 14), SelectedIndex = 0 });
        AutomationName(_color, Texts.T("Color", "Cor"));
        _color.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        foreach (var c in Colors)
        {
            var i = new ListBoxItem { Tag = c, Padding = new(7), Content = new System.Windows.Shapes.Ellipse { Width = 24, Height = 24, Fill = Row.Paint(c) } };
            AutomationName(i, c);
            _color.Items.Add(i);
            if (c == _old?.Color) _color.SelectedItem = i;
        }
        _folders = Text(Texts.T("Folders, one per line", "Pastas, uma por linha"), string.Join(Environment.NewLine, _old?.Folders ?? []), Texts.T("Terminals inside them fall into this group. A * at the end takes similar names too", "Terminais dentro delas caem neste grupo. Um * no fim pega também nomes parecidos"), true);
        _browser = Check(Texts.T("A browser for this group, with separate logins", "Um navegador para este grupo, com logins separados"), _old?.Browser is { Enabled: true });
        if (_old is not null) _remove = Check(Texts.T("Delete this group (nothing inside is deleted)", "Apagar este grupo (nada de dentro é apagado)"), false);
    }

    private static void AutomationName(DependencyObject o, string n) => System.Windows.Automation.AutomationProperties.SetName(o, n);

    protected override async Task<(Request, string)> Build()
    {
        // The current settings, not the ones from when the dialog opened.
        var settings = (await Send(new() { Command = "state" })).State!.Settings;
        var at = settings.Groups.FindIndex(g => g.Name == _old?.Name);
        if (_remove?.IsChecked == true) { if (at >= 0) settings.Groups.RemoveAt(at); return (new() { Command = "settings", Settings = settings }, Texts.T("Group deleted", "Grupo apagado")); }
        var name = _name.Text.Trim();
        if (name.Length == 0) throw new ArgumentException(Texts.T("Give it a name.", "Dê um nome."));
        if (settings.Groups.Where((_, i) => i != at).Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException(Texts.T("There is already a group with this name.", "Já existe um grupo com esse nome."));
        var g = new GroupConfig
        {
            Name = name, Color = (string)((ListBoxItem)_color.SelectedItem).Tag, Folders = _folders.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            Browser = _browser.IsChecked == true ? new() { Enabled = true, Port = _old?.Browser?.Port ?? 0, StartPage = _old?.Browser?.StartPage ?? "" } : null,
        };
        if (at >= 0) settings.Groups[at] = g; else settings.Groups.Add(g);
        return (new() { Command = "settings", Settings = settings, Text = _old?.Name, Id = name }, Texts.T("Saved", "Salvo"));
    }
}

public sealed class RecentDialog : FormDialog
{
    private readonly ListBox _list;
    private readonly ComboBox _permission, _group;

    public RecentDialog(StateView? s, List<RecentSession> recent, string? group) : base(s, Texts.T("Resume a past conversation", "Retomar uma conversa antiga"), Texts.T("Open", "Abrir"), 620)
    {
        _list = Put(new ListBox { Height = 290, Margin = new(0, 0, 0, 14) });
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        foreach (var r in recent)
        {
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = r.Title, TextTrimming = TextTrimming.CharacterEllipsis });
            p.Children.Add(new TextBlock { Text = $"{r.At.LocalDateTime:dd/MM HH:mm}  ·  {r.Folder}", Style = Look("Quiet") });
            _list.Items.Add(new ListBoxItem { Content = p, Tag = r, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        if (recent.Count == 0) Note(Texts.T("No conversation was found.", "Nenhuma conversa foi encontrada."));
        _permission = PermissionPick(null);
        _group = GroupPick(group);
    }

    protected override Task<(Request, string)> Build()
    {
        if ((_list.SelectedItem as ListBoxItem)?.Tag is not RecentSession r) throw new ArgumentException(Texts.T("Choose a conversation.", "Escolha uma conversa."));
        return Task.FromResult((new Request { Command = "open", Session = new() { Cli = r.Cli, Folder = r.Folder, SessionId = r.SessionId, Name = r.Title.Length > 50 ? r.Title[..50].Trim() : r.Title, Group = ValueOf(_group), Permission = ValueOf(_permission) } }, ""));
    }
}

public sealed class SettingsDialog : FormDialog
{
    private readonly CheckBox _windows, _restore, _hidden;
    private readonly TextBox _agents, _courier;
    private readonly ComboBox _theme, _language;

    public SettingsDialog(StateView? s) : base(s, Texts.T("Settings", "Configurações"), Texts.T("Save", "Salvar"), 520)
    {
        var x = State.Settings;
        _windows = Check(Texts.T("Start with Windows", "Iniciar com o Windows"), State.StartsWithWindows);
        _restore = Check(Texts.T("After a restart, reopen the terminals that were open", "Depois de reiniciar, reabrir os terminais que estavam abertos"), x.RestoreSessions);
        _hidden = Check(Texts.T("Reopen them hidden", "Reabrir escondidos"), x.RestoreHidden);
        Put(new Border { Height = 8 });
        _theme = Pick(Texts.T("Theme", "Tema"), [new("system", Texts.T("Same as Windows", "Igual ao Windows")), new("light", Texts.T("Light", "Claro")), new("dark", Texts.T("Dark", "Escuro"))], x.Theme);
        _language = Pick(Texts.T("Language (after reopening)", "Idioma (ao reabrir)"), [new("system", Texts.T("Same as Windows", "Igual ao Windows")), new("en", "English"), new("pt", "Português")], x.Language);
        _agents = FolderField(Texts.T("Agents folder", "Pasta dos agentes"), x.AgentsFolder);
        _courier = FolderField(Texts.T("whatsapp-agent-courier folder (optional)", "Pasta do whatsapp-agent-courier (opcional)"), x.CourierFolder);
    }

    protected override async Task<(Request, string)> Build()
    {
        var x = (await Send(new() { Command = "state" })).State!.Settings;
        (x.RestoreSessions, x.RestoreHidden, x.Theme, x.Language) = (_restore.IsChecked == true, _hidden.IsChecked == true, ValueOf(_theme), ValueOf(_language));
        (x.AgentsFolder, x.CourierFolder) = (_agents.Text.Trim(), _courier.Text.Trim());
        if (x.CourierFolder.Length > 0 && !File.Exists(Path.Combine(x.CourierFolder, "client", "courier.py"))) throw new ArgumentException(Texts.T("whatsapp-agent-courier is not in this folder.", "O whatsapp-agent-courier não está nessa pasta."));
        if (_windows.IsChecked != State.StartsWithWindows) await Send(new() { Command = "startup", Flag = _windows.IsChecked == true });
        App.UseTheme(x.Theme);
        return (new() { Command = "settings", Settings = x }, Texts.T("Saved", "Salvo"));
    }
}
