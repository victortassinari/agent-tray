using AgentTray.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Material.Icons;
using Material.Icons.Avalonia;

namespace AgentTray.Window;

/// <summary>A dialog made of a title, fields and two buttons. It only closes when the resident accepts; otherwise it shows why.</summary>
public abstract class FormDialog : UserControl
{
    private readonly StackPanel _fields = new() { Margin = new(0, 0, 14, 0) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), IsVisible = false };
    private readonly Button _ok, _cancel;
    public Func<Request, Task<Response>> Send { get; set; } = null!;
    /// <summary>Called when the dialog ends, with what to tell the person, or nothing.</summary>
    public Action<string> Done { get; set; } = _ => { };
    protected StateView State { get; }

    protected FormDialog(StateView? state, string title, string ok, double width = 480)
    {
        State = state ?? new();
        (MaxWidth, MaxHeight) = (width, 660);
        _error[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Danger").ToBinding();
        _ok = new Button { Content = ok, IsDefault = true, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "main" } };
        _ok.Click += async (_, _) => await Accept();
        _cancel = new Button { Content = Texts.T("Cancel", "Cancelar"), IsCancel = true, Classes = { "flat" } };
        _cancel.Click += (_, _) => Done("");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0), Spacing = 8, Children = { _cancel, _ok } };
        var all = new DockPanel { Margin = new(26, 24, 26, 20) };
        void Dock(Control e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Dock(new TextBlock { Text = title, Classes = { "title" } }, Avalonia.Controls.Dock.Top);
        Dock(buttons, Avalonia.Controls.Dock.Bottom);
        Dock(_error, Avalonia.Controls.Dock.Bottom);
        all.Children.Add(new ScrollViewer { Content = _fields });
        Content = all;
    }

    public void FocusFirst() => Dispatcher.UIThread.Post(() => _fields.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(x => x is TextBox or CheckBox or ComboBox or ListBox && x.Focusable)?.Focus(), DispatcherPriority.Loaded);

    protected internal abstract Task<(Request Request, string Done)> Build();

    /// <summary>The answer, in a dialog that only shows something and stays open.</summary>
    protected virtual bool Shows(Response a) => false;
    protected void OnlyShows() => _cancel.Content = Texts.T("Close", "Fechar");

    protected async Task Accept()
    {
        _ok.IsEnabled = false;
        try
        {
            var (request, done) = await Build();
            var a = await Send(request);
            if (a.Ok) { _error.IsVisible = false; if (!Shows(a)) Done(done); return; }
            Fail(a.Error ?? "error");
        }
        catch (Exception e) when (e is ArgumentException or TimeoutException or IOException) { Fail(e is TimeoutException ? Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.") : e.Message); }
        finally { _ok.IsEnabled = true; }
    }

    protected void Fail(string text) { _error.Text = text; _error.IsVisible = true; }

    // ---------------------------------------------------------------- fields

    protected T Put<T>(T e) where T : Control { _fields.Children.Add(e); return e; }

    /// <summary>A field with its name above and, below, a short explanation.</summary>
    protected T Field<T>(string label, T e, string? helper = null, Control? beside = null) where T : Control
    {
        AutomationProperties.SetName(e, label);
        Control body = e;
        if (beside is not null) { DockPanel.SetDock(beside, Dock.Right); body = new DockPanel { Children = { beside, e } }; }
        var p = new StackPanel { Margin = new(0, 0, 0, 14), Children = { new TextBlock { Text = label, Classes = { "quiet" }, Margin = new(2, 0, 0, 5) }, body } };
        if (helper is not null) p.Children.Add(new TextBlock { Text = helper, Classes = { "quiet" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(2, 5, 0, 0) });
        Put(p);
        return e;
    }

    protected TextBox Text(string label, string? value, string? helper = null, bool lines = false) =>
        Field(label, new TextBox { Text = value ?? "", Classes = { "field" }, AcceptsReturn = lines, TextWrapping = lines ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = lines ? 66 : 42, MaxHeight = lines ? 110 : double.PositiveInfinity, VerticalContentAlignment = lines ? VerticalAlignment.Top : VerticalAlignment.Center }, helper);

    protected TextBox FolderField(string label, string? value)
    {
        var t = new TextBox { Text = value ?? "", Classes = { "field" } };
        var b = new Button { Classes = { "small" }, Content = new MaterialIcon { Kind = MaterialIconKind.FolderSearchOutline }, Margin = new(6, 0, 0, 0) };
        ToolTip.SetTip(b, Texts.T("Choose", "Escolher"));
        AutomationProperties.SetName(b, $"{Texts.T("Choose", "Escolher")}: {label}");
        b.Click += async (_, _) =>
        {
            var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            var start = Directory.Exists(t.Text) ? await storage.TryGetFolderFromPathAsync(t.Text) : null;
            if ((await storage.OpenFolderPickerAsync(new() { SuggestedStartLocation = start })).FirstOrDefault()?.TryGetLocalPath() is { } f) t.Text = f.Length > 3 ? f.TrimEnd('/', '\\') : f;
        };
        return Field(label, t, null, b);
    }

    protected sealed record Choice(string Value, string Label) { public override string ToString() => Label; }

    protected ComboBox Pick(string label, IEnumerable<Choice> choices, string? value, bool free = false)
    {
        var l = choices.ToList();
        var c = new ComboBox { ItemsSource = l, Classes = { "field" }, IsEditable = free };
        c.SelectedItem = l.FirstOrDefault(x => x.Value == value) ?? (free ? null : l.FirstOrDefault());
        if (free) c.Text = (c.SelectedItem as Choice)?.Label ?? value ?? "";
        return Field(label, c);
    }

    protected static string ValueOf(ComboBox c) => c.IsEditable && (c.SelectedItem as Choice)?.Label != c.Text ? (c.Text ?? "").Trim() : (c.SelectedItem as Choice)?.Value ?? "";

    protected CheckBox Check(string label, bool value) => Put(new CheckBox { Content = label, IsChecked = value, Margin = new(2, 2, 0, 10) });
    protected void Heading(string text) => Put(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new(2, 10, 0, 10) });
    protected TextBlock Note(string text) => Put(new TextBlock { Text = text, Classes = { "quiet" }, TextTrimming = TextTrimming.None, TextWrapping = TextWrapping.Wrap, Margin = new(2, 0, 0, 14) });

    protected ComboBox GroupPick(string? value) => Pick(Texts.T("Group", "Grupo"), State.Settings.Groups.Select(g => new Choice(g.Name, g.Name)).Prepend(new("", Texts.T("Automatic, by folder", "Automático, pela pasta"))), value ?? "");
    protected ComboBox CliPick(string? value) => Pick("CLI", (State.Clis.Count > 0 ? State.Clis : ["claude"]).Union(value is null ? [] : [value]).Select(c => new Choice(c, Row.CliLabel(c))), value ?? "claude");

    /// <summary>What the CLI says it has, asked when the dialog is already on the screen. Any other name can be typed.</summary>
    protected ComboBox ModelPick(ComboBox cli, string? value)
    {
        Choice None(string c) => new("", State.Settings.Models.GetValueOrDefault(c) is { } m ? $"{Texts.T("Default", "Padrão")}: {m}" : Texts.T("Default of the CLI", "Padrão do CLI"));
        var m = Pick(Texts.T("Model", "Modelo"), [None(ValueOf(cli))], value ?? "", true);
        cli.SelectionChanged += (_, _) => { m.ItemsSource = new List<Choice> { None(ValueOf(cli)) }; m.SelectedIndex = 0; m.Text = None(ValueOf(cli)).Label; Fill(m, () => ValueOf(cli), None); };
        Fill(m, () => ValueOf(cli), None);
        return m;
    }

    protected void Fill(ComboBox m, Func<string> cli, Func<string, Choice> none) => Dispatcher.UIThread.Post(async () =>
    {
        var of = cli();
        List<string> models;
        try { models = (await Send(new() { Command = "models", Id = of })).Models ?? []; }
        catch (Exception e) when (e is TimeoutException or IOException) { return; }
        if (cli() != of) return; // another one was chosen meanwhile
        var (chosen, text) = (ValueOf(m), m.Text);
        var list = models.Select(x => new Choice(x, x)).Prepend(none(of)).ToList();
        m.ItemsSource = list;
        m.SelectedItem = list.FirstOrDefault(x => x.Value == chosen);
        m.Text = text;
    });

    /// <summary>Only for who has accounts: of claude-swap in Claude Code, or the ones of Codex.</summary>
    protected ComboBox AccountPick(ComboBox cli, string? value)
    {
        var first = ValueOf(cli);
        List<Choice> Of(string cli)
        {
            var names = (cli == "codex" ? State.CodexAccounts : State.Accounts).Union(cli != first || value is null or Accounts.OfFolder ? [] : [value]).Select(a => new Choice(a, a));
            return cli == "codex" ? [new("", Texts.T("The one Codex uses by itself", "A que o Codex já usa")), .. names]
                : [new("", Texts.T("The active one", "A que estiver ativa")), new(Accounts.OfFolder, Texts.T("The one mapped to the folder", "A que está ligada à pasta")), .. names];
        }
        var c = Pick(Texts.T("Account", "Conta"), Of(first), value ?? "");
        void Look() => ((Control)c.Parent!).IsVisible = ValueOf(cli) switch { "claude" => State.Accounts.Count > 0 || first == "claude" && value is not null, "codex" => State.CodexAccounts.Count > 0 || first == "codex" && value is not null, _ => false };
        cli.SelectionChanged += (_, _) =>
        {
            var now = Of(ValueOf(cli)); // the same name in the other CLI is another account
            (c.ItemsSource, c.SelectedItem) = (now, now.FirstOrDefault(x => x.Value == (ValueOf(cli) == first ? value ?? "" : "")) ?? now[0]);
            Look();
        };
        Look();
        return c;
    }

    protected static string? AccountOf(ComboBox account, ComboBox cli) => ValueOf(cli) is "claude" or "codex" ? OrNull(ValueOf(account)) : null;

    protected ComboBox PermissionPick(string? value) => Pick(Texts.T("Permission", "Permissão"), Levels, value ?? Permissions.Safe);

    protected static List<Choice> Levels => [
        new(Permissions.Safe, Texts.T("Safe: asks, or refuses when nobody is there", "Segura: pergunta, ou recusa quando não há ninguém")),
        new(Permissions.Auto, Texts.T("Automatic: the CLI's reviewer decides", "Automática: o revisor do CLI decide")),
        new(Permissions.Full, Texts.T("Full: does everything without asking", "Total: faz tudo sem perguntar"))];

    /// <summary>Turned off, the terminal is always open.</summary>
    protected CheckBox Rest(bool on, bool can = true)
    {
        var c = Check(Texts.T("Hibernate when nobody uses it", "Hibernar quando ninguém estiver usando"), on);
        if (!can) { c.IsVisible = false; return c; }
        Note(Texts.T("Its program is closed to free memory, and the conversation stays. A message, or opening it here, brings it back. It never happens while something runs in it. Turned off, it stays open always.",
            "O programa dele é fechado para liberar memória, e a conversa fica guardada. Uma mensagem, ou abrir por aqui, traz de volta. Nunca acontece com algo rodando nele. Desligado, fica sempre aberto."));
        return c;
    }

    protected static string? OrNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class TerminalDialog : FormDialog
{
    private readonly TextBox _folder, _name;
    private readonly ComboBox _cli, _model, _permission, _group, _account, _host;
    private readonly CheckBox _startup, _hidden, _rest;
    private bool _warned;

    public TerminalDialog(StateView? s, string? group) : base(s, Texts.T("New terminal", "Novo terminal"), Texts.T("Open", "Abrir"))
    {
        _folder = FolderField(Texts.T("Folder", "Pasta"), State.Settings.Groups.FirstOrDefault(g => g.Name == group)?.Folders.FirstOrDefault()?.TrimEnd('*'));
        _name = Text(Texts.T("Name", "Nome"), "", Texts.T("Empty: the name of the folder", "Vazio: o nome da pasta"));
        _cli = CliPick(null);
        _account = AccountPick(_cli, null);
        _model = ModelPick(_cli, null);
        _permission = PermissionPick(State.Settings.TerminalPermission);
        _group = GroupPick(group);
        _host = Pick(Texts.T("Computer", "Computador"), State.Hosts.Select(h => new Choice(h, h)).Prepend(new("", Texts.T("This one", "Este"))), "", true);
        Note(Texts.T("Another one: its SSH name, or user@address. The folder and the CLI are the ones there. It needs a key: passwords are not kept.", "Outro: o nome dele no SSH, ou usuario@endereco. A pasta e o CLI são os de lá. Precisa de chave: senhas não são guardadas."));
        _startup = Check(Texts.T("Open whenever the computer starts", "Abrir sempre que o computador ligar"), false);
        _hidden = Check(Texts.T("Start hidden", "Começar escondido"), State.Settings.OpenHidden);
        _rest = Rest(true);
    }

    protected internal override Task<(Request, string)> Build()
    {
        var host = OrNull(ValueOf(_host));
        if (host is null && !Directory.Exists(_folder.Text!)) throw new ArgumentException(Texts.T("Choose a folder that exists.", "Escolha uma pasta que exista."));
        // The CLI will ask whether to trust it, and a yes there would be for the whole disk.
        if (host is null && !_warned && !State.Settings.TrustFolders && Path.GetPathRoot(Path.GetFullPath(_folder.Text!)) == Path.GetFullPath(_folder.Text!))
        {
            _warned = true;
            throw new ArgumentException(Texts.T("This is the whole disk. Choose the folder of the project, or press Open again if that is what you want.", "Isto é o disco inteiro. Escolha a pasta do projeto, ou clique em Abrir de novo se for isso mesmo."));
        }
        return Task.FromResult((new Request
        {
            Command = "open", Flag = _hidden.IsChecked == true,
            Session = new() { Host = host, Account = AccountOf(_account, _cli), Folder = _folder.Text!, Name = _name.Text!.Trim(), Cli = ValueOf(_cli), Model = OrNull(ValueOf(_model)), Permission = ValueOf(_permission), Group = ValueOf(_group), OpenAtStartup = _startup.IsChecked == true, Hibernates = _rest.IsChecked == true },
        }, _hidden.IsChecked == true ? Texts.T("Opened, hidden. The arrow on its card shows it.", "Aberto, escondido. A seta no cartão mostra a janela.") : ""));
    }
}

public sealed class SessionDialog : FormDialog
{
    private readonly ItemView _item;
    private readonly TextBox _name;
    private readonly ComboBox _group;
    private readonly CheckBox _startup, _rest;

    public SessionDialog(StateView? s, ItemView item) : base(s, item.Saved ? Texts.T("Edit terminal", "Editar terminal") : Texts.T("Keep in Agent Tray", "Guardar no Agent Tray"), Texts.T("Save", "Salvar"))
    {
        _item = item;
        _name = Text(Texts.T("Name", "Nome"), item.Name);
        _group = GroupPick(item.Group);
        _startup = Check(Texts.T("Open whenever the computer starts", "Abrir sempre que o computador ligar"), item.OpenAtStartup);
        _rest = Rest(item.Hibernates, item.Host is null && item.Cli != "agy");
        if (!item.Saved) Note(Texts.T("It was opened in another window. When you reopen it from here, it can also be hidden.", "Ela foi aberta em outra janela. Quando você a reabrir por aqui, também dará para escondê-la."));
    }

    protected internal override Task<(Request, string)> Build() => Task.FromResult((new Request
    {
        Command = "save", Id = _item.Id, Session = new() { Name = _name.Text!.Trim(), Group = ValueOf(_group), OpenAtStartup = _startup.IsChecked == true, Hibernates = _rest.IsChecked == true, Model = _item.Model, Permission = "" },
    }, Texts.T("Saved", "Salvo")));
}

public sealed class AgentDialog : FormDialog
{
    private readonly string? _id;
    private readonly AgentConfig _a;
    private readonly TextBox _name, _description, _port, _conversation, _project, _mcp, _messages, _tokens, _limit, _daily;
    private readonly TextBox? _newGroup;
    private readonly ComboBox _cli, _model, _effort, _permission, _group, _account;
    private readonly CheckBox _enabled, _browser, _service;

    public AgentDialog(StateView? s, AgentConfig? a, string? group, string? id = null, string? wants = null) : base(s, a is null ? Texts.T("New agent", "Novo agente") : Texts.T("Edit agent", "Editar agente"), a is null ? Texts.T("Create", "Criar") : Texts.T("Save", "Salvar"), 520)
    {
        (_id, _a) = (id, a ?? new() { Permission = Permissions.Auto });
        if (wants is not null) Note("⚠️ " + wants);
        _name = Text(Texts.T("Name", "Nome"), _a.Name);
        _description = Text(Texts.T("What it does", "O que ele faz"), _a.Description, null, true);
        _cli = CliPick(a?.Cli);
        _account = AccountPick(_cli, a?.Account);
        _model = ModelPick(_cli, _a.Model);
        _effort = Pick(Texts.T("Reasoning effort", "Esforço de raciocínio"), new[] { "low", "medium", "high" }.Select(x => new Choice(x, x)).Prepend(new("", Texts.T("Default of the CLI", "Padrão do CLI"))), _a.Effort ?? "", true);
        _permission = PermissionPick(_a.Permission);
        _group = GroupPick(a?.Group ?? group);
        _enabled = Check(Texts.T("On", "Ligado"), _a.Enabled);
        Heading("WhatsApp");
        Note(Texts.T("Optional. Alias and project of a conversation in whatsapp-agent-courier. Whoever writes there wakes the agent.", "Opcional. Apelido e projeto de uma conversa do whatsapp-agent-courier. Quem escrever lá acorda o agente."));
        if (a is null && State.Settings.CourierFolder.Length > 0)
            _newGroup = Text(Texts.T("Create a group for it", "Criar um grupo para ele"), "", Texts.T("Name of the new group, with only you in it. Leave the two fields below empty.", "Nome do grupo novo, só com você dentro. Deixe os dois campos de baixo vazios."));
        _conversation = Text(Texts.T("Conversation", "Conversa"), _a.Inbox?.Conversation);
        _project = Text(Texts.T("Project", "Projeto"), _a.Inbox?.Project);
        Heading(Texts.T("Customer service", "Atendimento"));
        _service = Check(Texts.T("It talks to customers or strangers", "Ele conversa com clientes ou desconhecidos"), _a.Service is { Enabled: true });
        Note(Texts.T("It only answers: no files, no commands, none of your settings, and each person has a separate conversation. Only Claude Code, Codex and opencode.", "Ele só responde: sem arquivos, sem comandos, sem as suas configurações, e cada pessoa tem uma conversa separada. Só Claude Code, Codex e opencode."));
        _messages = Text(Texts.T("Messages a day, for each person", "Mensagens por dia, para cada pessoa"), (_a.Service ?? new()).MessagesPerDay.ToString());
        _tokens = Text(Texts.T("Tokens a day, for everyone together", "Tokens por dia, para todos juntos"), (_a.Service ?? new()).TokensPerDay.ToString());
        _limit = Text(Texts.T("What to say when the limit is reached", "O que dizer quando chegar ao limite"), _a.Service?.LimitText, Texts.T("Empty: the standard text", "Vazio: o texto padrão"));
        _daily = Text(Texts.T("Tokens a day before it asks you", "Tokens por dia antes de perguntar a você"), _a.DailyTokens > 0 ? _a.DailyTokens.ToString() : "", Texts.T("Empty: no limit", "Vazio: sem limite"));
        void Look() { foreach (var t in new[] { _messages, _tokens, _limit }) ((Control)t.Parent!).IsVisible = _service.IsChecked == true; ((Control)_daily.Parent!).IsVisible = _service.IsChecked != true; }
        _service.IsCheckedChanged += (_, _) => Look();
        Look();
        Heading(Texts.T("Browser", "Navegador"));
        _browser = Check(Texts.T("A browser of its own, with separate logins", "Um navegador só dele, com logins separados"), _a.Browser is { Enabled: true });
        _port = Text(Texts.T("Control port", "Porta de controle"), _a.Browser is { Port: > 0 } b ? b.Port.ToString() : "", Texts.T("Only if the agent should drive it. Any program on this computer can use this port.", "Só se o agente for dirigi-lo. Qualquer programa deste computador pode usar essa porta."));
        Heading(Texts.T("Advanced", "Avançado"));
        _mcp = Text(Texts.T("MCP file (Claude Code)", "Arquivo de MCP (Claude Code)"), _a.McpConfig, Texts.T("In the agent's folder. With it, only these servers load: fewer tokens.", "Na pasta do agente. Com ele, só esses servidores carregam: menos tokens."));
        if (a is null) Note(Texts.T("Its rules go in AGENTS.md and its skills in .claude/skills, in the folder that will be created.", "As regras dele ficam no AGENTS.md e as skills em .claude/skills, na pasta que será criada."));
    }

    protected internal override Task<(Request, string)> Build()
    {
        if (_name.Text!.Trim().Length == 0) throw new ArgumentException(Texts.T("Give it a name.", "Dê um nome."));
        var port = 0;
        if (_port.Text!.Trim().Length > 0 && (!int.TryParse(_port.Text!, out port) || port is < 1024 or > 65535)) throw new ArgumentException(Texts.T("The port goes from 1024 to 65535.", "A porta vai de 1024 a 65535."));
        var inbox = _conversation.Text!.Trim().Length > 0;
        if (inbox && _project.Text!.Trim().Length == 0) throw new ArgumentException(Texts.T("The conversation needs its project.", "A conversa precisa do projeto dela."));
        (_a.Name, _a.Description, _a.Cli, _a.Model, _a.Effort) = (_name.Text!.Trim(), _description.Text!.Trim(), ValueOf(_cli), OrNull(ValueOf(_model)), OrNull(ValueOf(_effort)));
        (_a.Permission, _a.Group, _a.Enabled, _a.McpConfig) = (ValueOf(_permission), ValueOf(_group), _enabled.IsChecked == true, OrNull(_mcp.Text!));
        _a.Account = AccountOf(_account, _cli);
        var newGroup = _newGroup is null ? null : OrNull(_newGroup.Text!);
        if (newGroup is not null && inbox) throw new ArgumentException(Texts.T("Either a new group or a conversation that exists, not both.", "Ou um grupo novo ou uma conversa que já existe, não os dois."));
        static int Count(TextBox t) => int.TryParse(t.Text!.Trim(), out var n) && n > 0 ? n : throw new ArgumentException(Texts.T("The limits are numbers above zero.", "Os limites são números acima de zero."));
        _a.DailyTokens = string.IsNullOrWhiteSpace(_daily.Text) || _daily.Text.Trim() == "0" ? 0 : Count(_daily);
        if (_service.IsChecked == true) _a.Service = new() { Enabled = true, MessagesPerDay = Count(_messages), TokensPerDay = Count(_tokens), LimitText = _limit.Text!.Trim() };
        else if (_a.Service is not null) _a.Service.Enabled = false;
        _a.Inbox = inbox ? new() { Conversation = _conversation.Text!.Trim(), Project = _project.Text!.Trim() } : null;
        _a.Browser = _browser.IsChecked == true ? new() { Enabled = true, Port = port, StartPage = _a.Browser?.StartPage ?? "", KeepOpen = _a.Browser?.KeepOpen ?? false } : null;
        return Task.FromResult((new Request { Command = _id is null ? "create-agent" : "save-agent", Id = _id, Agent = _a, Text = newGroup }, _id is null ? Texts.T("Agent created", "Agente criado") : Texts.T("Saved", "Salvo")));
    }
}

/// <summary>Who answers each WhatsApp and Telegram conversation.</summary>
public sealed class RoutesDialog : FormDialog
{
    private readonly List<(ConversationView View, ComboBox Agent, ComboBox Limit)> _lines = [];
    private readonly ComboBox? _approvals;
    private readonly string _approvalsBefore;

    public RoutesDialog(StateView? s, List<ConversationView> conversations) : base(s, Texts.T("Conversations", "Conversas"), Texts.T("Save", "Salvar"), 620)
    {
        Note(Texts.T("Choose the agent of each conversation. What arrives there wakes it, and the answer goes back to the same place. A Claude Code terminal can be chosen too: the message is typed in it when it is free, and it is opened if it is closed.", "Escolha o agente de cada conversa. O que chegar lá o acorda, e a resposta volta para o mesmo lugar. Um terminal do Claude Code também pode ser escolhido: a mensagem é digitada nele quando estiver livre, e ele é aberto se estiver fechado."));
        var agents = State.Items.Where(i => i.Kind == "agent").Select(i => new Choice(i.Id, i.Name)).ToList();
        var terminals = State.Items.Where(i => i is { Kind: "terminal", Saved: true, Cli: "claude", Host: null }).Select(i => new Choice("terminal:" + i.Id, $"{i.Name} ({Texts.T("terminal", "terminal")})")).ToList();
        foreach (var account in conversations.GroupBy(c => c.Account))
        {
            var f = account.First();
            Heading($"{(f.Channel == "telegram" ? "Telegram" : "WhatsApp")} · {account.Key}{(f.State == "connected" ? "" : Texts.T(" · disconnected", " · desconectado"))}");
            foreach (var c in account)
            {
                var name = c.Kind == "others" ? Texts.T("Whoever is not in the list", "Quem não está na lista") : c.Label.Length > 0 ? c.Label : c.Alias;
                if (c.Own) { Field(name, new TextBox { Text = agents.FirstOrDefault(a => a.Value == c.Agent)?.Label ?? c.Agent, IsReadOnly = true, Classes = { "field" } }, Texts.T("Set in the agent itself.", "Definido no próprio agente.")); continue; }
                var limit = new ComboBox { Width = 170, Margin = new(8, 0, 0, 0), Classes = { "field" }, IsVisible = c.Kind != "others", ItemsSource = new List<Choice>
                {
                    new("", Texts.T("The agent's own", "A do agente")), new(Permissions.Auto, Texts.T("At most automatic", "No máximo automática")), new(Permissions.Safe, Texts.T("Only talk", "Só conversar")),
                } };
                limit.SelectedIndex = c.Permission switch { Permissions.Auto => 1, Permissions.Safe => 2, _ => 0 };
                AutomationProperties.SetName(limit, $"{Texts.T("Permission", "Permissão")}: {name}");
                var choices = agents.Concat(c.Kind == "others" ? [] : terminals).Prepend(new("", Texts.T("Nobody", "Ninguém"))).ToList();
                var agent = new ComboBox { ItemsSource = choices, Classes = { "field" }, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = choices.FirstOrDefault(a => a.Value == c.Agent) ?? choices[0] };
                // A terminal keeps the permission it was opened with.
                TextBlock? careful = null;
                void Look()
                {
                    var terminal = ValueOf(agent).StartsWith("terminal:");
                    limit.IsVisible = c.Kind != "others" && !terminal;
                    if (!limit.IsVisible) limit.SelectedIndex = 0;
                    if (careful is not null) careful.IsVisible = terminal;
                }
                agent.SelectionChanged += (_, _) => Look();
                Field(name, agent, c.Kind == "others" ? Texts.T("Strangers included. Only an agent for customer service, which touches nothing on this computer.", "Inclui desconhecidos. Só um agente de atendimento, que não toca em nada deste computador.") : null, limit);
                if (c.Kind != "others") careful = Note(Texts.T("Everybody with `execute` in this conversation commands this terminal with all of its permission, as if they typed there.", "Todos com `execute` nesta conversa comandam este terminal com toda a permissão dele, como se digitassem nele."));
                Look();
                _lines.Add((c, agent, limit));
            }
        }
        _approvalsBefore = State.Settings.Approvals is { } now ? $"{now.Account}/{now.Conversation}" : "";
        if (conversations.Count == 0) { Note(Texts.T("The courier has no account yet.", "O courier ainda não tem nenhuma conta.")); return; }
        Heading(Texts.T("Approvals", "Aprovações"));
        var places = conversations.Where(c => c.Alias.Length > 0).Select(c => new Choice($"{c.Account}/{c.Alias}", $"{(c.Label.Length > 0 ? c.Label : c.Alias)} ({c.Account})")).Prepend(new("", Texts.T("Do not ask", "Não perguntar"))).ToList();
        // One that is gone stays chosen until the person changes it.
        if (_approvalsBefore.Length > 0 && !places.Any(p => p.Value == _approvalsBefore)) places.Add(new(_approvalsBefore, _approvalsBefore));
        _approvals = Pick(Texts.T("Where to ask me", "Onde me perguntar"), places, _approvalsBefore);
        Note(Texts.T("When an agent or a Claude Code terminal stops for an approval, the request goes there, and only the owner can answer it.", "Quando um agente ou um terminal do Claude Code parar para pedir aprovação, o pedido vai para lá, e só o dono pode responder."));
    }

    protected internal override async Task<(Request, string)> Build()
    {
        var changed = _lines.Select(l => (Old: l.View, New: new RouteConfig { Account = l.View.Account, Conversation = l.View.Alias, Agent = ValueOf(l.Agent), Permission = OrNull(ValueOf(l.Limit)) }))
            .Where(x => x.New.Agent != x.Old.Agent || x.New.Agent.Length > 0 && x.New.Permission != x.Old.Permission).Select(x => new Request { Command = "route", Route = x.New }).ToList();
        var approvals = _approvals is null ? _approvalsBefore : ValueOf(_approvals);
        foreach (var r in approvals == _approvalsBefore ? changed.SkipLast(1) : changed)
            if (await Send(r) is { Ok: false } a) throw new ArgumentException(a.Error);
        if (approvals != _approvalsBefore)
        {
            // After the routes, which are settings too.
            var x = (await Send(new() { Command = "state" })).State!.Settings;
            x.Approvals = approvals.Split('/', 2) is [var account, var conversation] ? new() { Account = account, Conversation = conversation } : null;
            return (new() { Command = "settings", Settings = x }, Texts.T("Saved", "Salvo"));
        }
        return (changed.LastOrDefault() ?? new() { Command = "state" }, Texts.T("Saved", "Salvo"));
    }
}

public sealed class GroupDialog : FormDialog
{
    private static readonly string[] Colors = ["#1A73E8", "#2979FF", "#00B0FF", "#00BFA5", "#43A047", "#FFB300", "#FB8C00", "#F4511E", "#EC407A", "#78909C"];
    private readonly GroupConfig? _old;
    private readonly TextBox _name, _folders;
    private readonly ListBox _color;
    private readonly CheckBox _browser;
    private readonly CheckBox? _remove;

    public GroupDialog(StateView? s, string? name) : base(s, name is null ? Texts.T("New group", "Novo grupo") : Texts.T("Edit group", "Editar grupo"), Texts.T("Save", "Salvar"))
    {
        _old = State.Settings.Groups.FirstOrDefault(g => g.Name == name);
        _name = Text(Texts.T("Name", "Nome"), _old?.Name);
        _color = Field(Texts.T("Color", "Cor"), new ListBox { Classes = { "plain", "rows" }, SelectionMode = SelectionMode.AlwaysSelected, ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()) });
        foreach (var c in Colors)
        {
            var i = new ListBoxItem { Tag = c, Padding = new(8), Content = new Ellipse { Width = 24, Height = 24, Fill = Row.Paint(c) } };
            AutomationProperties.SetName(i, c);
            _color.Items.Add(i);
            if (c == (_old?.Color ?? Colors[0])) _color.SelectedItem = i;
        }
        _folders = Text(Texts.T("Folders, one per line", "Pastas, uma por linha"), string.Join(Environment.NewLine, _old?.Folders ?? []), Texts.T("Terminals inside them fall into this group. A * at the end takes similar names too", "Terminais dentro delas caem neste grupo. Um * no fim pega também nomes parecidos"), true);
        _browser = Check(Texts.T("A browser for this group, with separate logins", "Um navegador para este grupo, com logins separados"), _old?.Browser is { Enabled: true });
        if (_old is not null) _remove = Check(Texts.T("Delete this group (nothing inside is deleted)", "Apagar este grupo (nada de dentro é apagado)"), false);
    }

    protected internal override async Task<(Request, string)> Build()
    {
        // The current settings, not the ones from when the dialog opened.
        var settings = (await Send(new() { Command = "state" })).State!.Settings;
        var at = settings.Groups.FindIndex(g => g.Name == _old?.Name);
        if (_remove?.IsChecked == true) { if (at >= 0) settings.Groups.RemoveAt(at); return (new() { Command = "settings", Settings = settings }, Texts.T("Group deleted", "Grupo apagado")); }
        var name = _name.Text!.Trim();
        if (name.Length == 0) throw new ArgumentException(Texts.T("Give it a name.", "Dê um nome."));
        if (settings.Groups.Where((_, i) => i != at).Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException(Texts.T("There is already a group with this name.", "Já existe um grupo com esse nome."));
        var g = new GroupConfig
        {
            Name = name, Color = (_color.SelectedItem as ListBoxItem)?.Tag as string ?? _old?.Color ?? Colors[0], Folders = _folders.Text!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            Browser = _browser.IsChecked == true ? new() { Enabled = true, Port = _old?.Browser?.Port ?? 0, StartPage = _old?.Browser?.StartPage ?? "", KeepOpen = _old?.Browser?.KeepOpen ?? false } : null,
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
        _list = Field(Texts.T("Conversation", "Conversa"), new ListBox { Height = 290, Classes = { "plain", "rows" } });
        foreach (var r in recent)
        {
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = r.Title, TextTrimming = TextTrimming.CharacterEllipsis });
            p.Children.Add(new TextBlock { Text = $"{r.At.LocalDateTime:dd/MM HH:mm}  ·  {r.Folder}", Classes = { "quiet" } });
            _list.Items.Add(new ListBoxItem { Content = p, Tag = r });
        }
        if (recent.Count == 0) Note(Texts.T("No conversation was found.", "Nenhuma conversa foi encontrada."));
        _permission = PermissionPick(State.Settings.TerminalPermission);
        _group = GroupPick(group);
    }

    protected internal override Task<(Request, string)> Build()
    {
        if ((_list.SelectedItem as ListBoxItem)?.Tag is not RecentSession r) throw new ArgumentException(Texts.T("Choose a conversation.", "Escolha uma conversa."));
        return Task.FromResult((new Request { Command = "open", Session = new() { Cli = r.Cli, Folder = r.Folder, SessionId = r.SessionId, Name = r.Title.Length > 50 ? r.Title[..50].Trim() : r.Title, Group = ValueOf(_group), Permission = ValueOf(_permission) } }, ""));
    }
}

/// <summary>What is left of each account, asked when it opens and again with its button.</summary>
public sealed class QuotasDialog : FormDialog
{
    private readonly StackPanel _list = new() { Spacing = 10 };
    private bool _fresh;

    public QuotasDialog(StateView? s) : base(s, Texts.T("Quotas of the accounts", "Cotas das contas"), Texts.T("Read again", "Ler de novo"), 620)
    {
        OnlyShows();
        Put(_list);
        _list.Children.Add(Quiet(Texts.T("Asking each CLI. It takes a few seconds.", "Perguntando a cada CLI. Leva alguns segundos.")));
        Dispatcher.UIThread.Post(async () => await Accept());
    }

    protected internal override Task<(Request, string)> Build()
    {
        var r = new Request { Command = "quotas", Flag = _fresh };
        _fresh = true; // the first time, what was read a moment ago is enough
        return Task.FromResult((r, ""));
    }

    protected override bool Shows(Response a)
    {
        _list.Children.Clear();
        var (all, now) = (a.Quotas ?? [], DateTimeOffset.Now);
        foreach (var q in all.Where(q => q.Status != QuotaView.Unsupported)) _list.Children.Add(Card(q, now));
        var none = all.Where(q => q.Status == QuotaView.Unsupported).Select(q => q.Cli == "claude" ? $"{Row.CliLabel(q.Cli)} ({Texts.T("needs claude-swap", "precisa do claude-swap")})" : Row.CliLabel(q.Cli)).ToList();
        if (none.Count > 0) _list.Children.Add(Quiet($"{Texts.T("These have no way to say their quota", "Estes não têm como dizer a cota")}: {string.Join(", ", none)}"));
        if (all.Count == 0) _list.Children.Add(Quiet(Texts.T("No CLI was found.", "Nenhum CLI foi encontrado.")));
        return true;
    }

    private static TextBlock Quiet(string text) => new() { Text = text, Classes = { "quiet" }, TextTrimming = TextTrimming.None, TextWrapping = TextWrapping.Wrap };
    private static string Color(double used) => used >= 100 ? App.Dark ? "#FF6E6E" : "#C62828" : used >= 80 ? App.Dark ? "#FFB300" : "#9A5B00" : App.Dark ? "#00BFA5" : "#00796B";
    private static string At(DateTimeOffset t, DateTimeOffset now) => t <= now ? Texts.T("now", "agora") : $"{t.LocalDateTime:dd/MM HH:mm} ({Texts.T("in", "em")} {Quotas.Span(t - now)})";

    private static Border Card(QuotaView q, DateTimeOffset now)
    {
        var (state, color) = q.Status switch
        {
            QuotaView.Full => (Texts.T("Full", "Esgotada"), Color(100)),
            QuotaView.Login => (Texts.T("Sign in again", "Entrar de novo"), Color(80)),
            QuotaView.Unavailable => (Texts.T("Unknown", "Não informada"), App.Dark ? "#A0A0AA" : "#5F5F68"),
            _ => ($"{100 - Quotas.Percent(100 - q.Free!.Value)}% {Texts.T("free", "livre")}", Color(100 - q.Free.Value)),
        };
        var name = string.Join("  ·  ", new[] { Row.CliLabel(q.Cli), q.Account }.OfType<string>());
        var head = new DockPanel { Margin = new(0, 0, 0, 2) };
        var right = new TextBlock { Text = state, FontWeight = FontWeight.SemiBold, Foreground = Row.Paint(color), TextWrapping = TextWrapping.Wrap, Margin = new(10, 0, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        var body = new StackPanel { Spacing = 5, Children = { head } };
        var about = new[] { q.Status == QuotaView.Full && q.BackAt is { } again ? $"{Texts.T("back", "volta")} {At(again, now)}" : null, q.Plan, q.Active ? Texts.T("in use by default", "em uso por padrão") : null, q.Detail, q.ReadAt is { } read && now - read > TimeSpan.FromMinutes(15) ? Texts.T($"read {Quotas.Span(now - read)} ago", $"lida há {Quotas.Span(now - read)}") : null,
            q.Status != QuotaView.Login && q.LoginEndsAt is { } ends && ends - now < TimeSpan.FromDays(3) ? $"{Texts.T("sign in again by", "entrar de novo até")} {At(ends, now)}" : null }.OfType<string>().ToList();
        if (about.Count > 0) body.Children.Add(Quiet(string.Join("  ·  ", about)));
        foreach (var l in q.Limits)
        {
            var used = Quotas.Percent(l.Used);
            var label = l.Scope is null ? l.Window : $"{l.Scope}  {l.Window}";
            var when = l.ResetsAt is { } at && l.Used > 0 ? $"{Texts.T("resets", "renova")} {At(at, now)}" : "";
            var line = new DockPanel();
            var number = new TextBlock { Text = $"{used}%", Width = 42, TextAlignment = TextAlignment.Right };
            DockPanel.SetDock(number, Dock.Right);
            line.Children.Add(number);
            line.Children.Add(new TextBlock { Text = when.Length > 0 ? $"{label}  ·  {when}" : label, Classes = { "quiet" } });
            var bar = new Grid { Height = 6, ColumnDefinitions = [new(Math.Max(used, 0), GridUnitType.Star), new(100 - used, GridUnitType.Star)] };
            var (back, fill) = (new Border { CornerRadius = new(3), Background = Row.Paint("#8A8A94", 0.25) }, new Border { CornerRadius = new(3), Background = Row.Paint(Color(l.Used)) });
            Grid.SetColumnSpan(back, 2);
            bar.Children.Add(back);
            bar.Children.Add(fill);
            AutomationProperties.SetName(bar, $"{name}, {label}: {used}% {Texts.T("used", "usado")}");
            body.Children.Add(new StackPanel { Spacing = 3, Children = { line, bar } });
        }
        return new Border { CornerRadius = new(12), Padding = new(14, 10, 14, 12), Background = Row.Paint("#8A8A94", 0.10), Child = body };
    }
}

public sealed class SettingsDialog : FormDialog
{
    private readonly CheckBox _windows, _restore, _hidden, _continue, _rest, _new, _trust, _written, _received;
    private readonly TextBox _agents, _courier, _accounts;
    private readonly ComboBox _theme, _language, _permission;
    private readonly Dictionary<string, ComboBox> _models = [];

    public SettingsDialog(StateView? s) : base(s, Texts.T("Settings", "Configurações"), Texts.T("Save", "Salvar"), 520)
    {
        var x = State.Settings;
        _windows = Check(Texts.T("Start with the computer", "Iniciar com o computador"), State.StartsWithWindows);
        _restore = Check(Texts.T("After a restart, reopen the terminals that were open", "Depois de reiniciar, reabrir os terminais que estavam abertos"), x.RestoreSessions);
        _hidden = Check(Texts.T("Reopen them hidden", "Reabrir escondidos"), x.RestoreHidden);
        _continue = Check(Texts.T("Tell the ones that were working to go on", "Mandar continuar os que estavam trabalhando"), x.ContinueWork);
        _rest = Check(Texts.T($"Let terminals hibernate after {Minutes(x)} minutes without use", $"Deixar os terminais hibernarem depois de {Minutes(x)} minutos sem uso"), x.HibernateAfter > 0);
        _new = Check(Texts.T("Open new terminals hidden", "Abrir terminais novos escondidos"), x.OpenHidden);
        _trust = Check(Texts.T("Always trust the folders I open", "Confiar sempre nas pastas que eu abrir"), x.TrustFolders);
        Note(Texts.T("Claude Code asks this in a new folder. Turned on, Agent Tray answers yes, and files there can run code. Not on macOS.", "O Claude Code pergunta isso numa pasta nova. Ligado, o Agent Tray responde que sim, e os arquivos de lá podem rodar código. Não funciona no macOS."));
        _permission = Pick(Texts.T("Permission of new terminals", "Permissão dos terminais novos"), Levels, x.TerminalPermission);
        Note(Texts.T("For the ones that do not choose one. What an agent opens never has more than the agent.", "Para os que não escolhem uma. O que um agente abre nunca tem mais do que ele."));
        _written = Check(Texts.T("Claude Code asks where you last spoke", "O Claude Code pergunta por onde você falou por último"), x.WrittenQuestions);
        Note(Texts.T("In the terminals opened here from now on: no box of questions that waits on the screen. The question arrives in the conversation of the approvals, and your answer goes back to the terminal.", "Nos terminais abertos aqui de agora em diante: sem caixa de pergunta parada na tela. A pergunta chega na conversa das aprovações, e a sua resposta volta para o terminal."));
        Put(new Border { Height = 8 });
        _theme = Pick(Texts.T("Theme", "Tema"), [new("system", Texts.T("Same as the system", "Igual ao sistema")), new("light", Texts.T("Light", "Claro")), new("dark", Texts.T("Dark", "Escuro"))], x.Theme);
        _language = Pick(Texts.T("Language (after reopening)", "Idioma (ao reabrir)"), [new("system", Texts.T("Same as the system", "Igual ao sistema")), new("en", "English"), new("pt", "Português")], x.Language);
        _agents = FolderField(Texts.T("Agents folder", "Pasta dos agentes"), x.AgentsFolder);
        _courier = FolderField(Texts.T("whatsapp-agent-courier folder (optional)", "Pasta do whatsapp-agent-courier (opcional)"), x.CourierFolder);
        _received = Check(Texts.T("Tell who writes that the message arrived", "Avisar quem escreve que a mensagem chegou"), x.ReceivedAfter > 0);
        Note(Texts.T("In WhatsApp and Telegram: at once when the agent or the terminal is busy, or after a minute without an answer. Once for each queue, and it uses no model.", "No WhatsApp e no Telegram: na hora, se o agente ou o terminal estiver ocupado, ou depois de um minuto sem resposta. Uma vez por fila, e não gasta modelo."));
        _accounts = Text(Texts.T("Accounts of Claude that share conversations", "Contas do Claude que compartilham conversas"), string.Join('\n', x.CopyBetween ?? []),
            Texts.T("One group in each line, as Work: me@example.com, @example.org. Inside a group, a conversation goes on in the other account without asking you. In any other case you are asked. Empty: always asks.",
                "Um grupo por linha, como Trabalho: eu@exemplo.com, @exemplo.org. Dentro de um grupo, a conversa continua na outra conta sem perguntar. Em qualquer outro caso, você é perguntado. Vazio: pergunta sempre."), true);
        Heading(Texts.T("Default models", "Modelos padrão"));
        Note(Texts.T("For agents and new terminals that do not choose one.", "Para agentes e terminais novos que não escolhem um."));
        foreach (var c in State.Clis)
        {
            Choice None(string _) => new("", Texts.T("Default of the CLI", "Padrão do CLI"));
            var m = _models[c] = Pick(Row.CliLabel(c), [None(c)], x.Models.GetValueOrDefault(c) ?? "", true);
            Fill(m, () => c, None);
        }
    }

    private static int Minutes(Settings x) => x.HibernateAfter > 0 ? x.HibernateAfter : new Settings().HibernateAfter;

    protected internal override async Task<(Request, string)> Build()
    {
        var x = (await Send(new() { Command = "state" })).State!.Settings;
        x.HibernateAfter = _rest.IsChecked == true ? Minutes(x) : 0;
        (x.RestoreSessions, x.RestoreHidden, x.Theme, x.Language) = (_restore.IsChecked == true, _hidden.IsChecked == true, ValueOf(_theme), ValueOf(_language));
        x.ContinueWork = _continue.IsChecked == true;
        x.TerminalPermission = ValueOf(_permission);
        x.WrittenQuestions = _written.IsChecked == true;
        x.CopyBetween = AccountGroup.Read(_accounts.Text ?? "");
        (x.OpenHidden, x.TrustFolders) = (_new.IsChecked == true, _trust.IsChecked == true);
        (x.AgentsFolder, x.CourierFolder) = (_agents.Text!.Trim(), _courier.Text!.Trim());
        // A time chosen in the command line stays.
        x.ReceivedAfter = _received.IsChecked != true ? 0 : x.ReceivedAfter > 0 ? x.ReceivedAfter : new Settings().ReceivedAfter;
        foreach (var (cli, m) in _models) if (OrNull(ValueOf(m)) is { } chosen) x.Models[cli] = chosen; else x.Models.Remove(cli);
        if (x.CourierFolder.Length > 0 && !File.Exists(Path.Combine(x.CourierFolder, "client", "courier.py"))) throw new ArgumentException(Texts.T("whatsapp-agent-courier is not in this folder.", "O whatsapp-agent-courier não está nessa pasta."));
        if (_windows.IsChecked != State.StartsWithWindows) await Send(new() { Command = "startup", Flag = _windows.IsChecked == true });
        App.UseTheme(x.Theme);
        return (new() { Command = "settings", Settings = x }, Texts.T("Saved", "Salvo"));
    }
}
