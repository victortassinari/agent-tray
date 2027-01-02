using AgentTray.Core;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Material.Icons;
using Material.Icons.Avalonia;

namespace AgentTray.Window;

/// <summary>Accounts of Claude that trust each other: the groups, which accounts are in each one, and what was copied without asking.</summary>
public sealed class AccountsDialog : FormDialog
{
    private readonly StackPanel _list = new() { Spacing = 8, Margin = new(0, 0, 0, 14) }, _made = new() { Spacing = 8, Margin = new(0, 0, 0, 6) };
    private readonly WrapPanel _known = new() { Margin = new(0, -6, 0, 8) };
    private readonly TextBlock _title;
    private readonly TextBox _name, _accounts;
    private AccountsView _all = new();
    private string? _old;

    public AccountsDialog(StateView? s) : base(s, Texts.T("Accounts of Claude", "Contas do Claude"), Texts.T("Save this group", "Salvar este grupo"), 620)
    {
        OnlyShows();
        Note(Texts.T("When a conversation of one account is opened in another, Claude Code asks whether to copy it. Between accounts of the same group, Agent Tray answers yes for you, that one time. In any other case, you are asked.",
            "Quando uma conversa de uma conta é aberta em outra, o Claude Code pergunta se pode copiar. Entre contas do mesmo grupo, o Agent Tray responde que sim por você, só naquela vez. Em qualquer outro caso, você é perguntado."));
        Put(_list);
        _title = Put(new TextBlock { FontWeight = FontWeight.SemiBold, Margin = new(2, 10, 0, 10) });
        _name = Text(Texts.T("Name of the group", "Nome do grupo"), "");
        _accounts = Text(Texts.T("Accounts, one in each line", "Contas, uma por linha"), "", Texts.T("A whole e-mail, or @company.com for everybody of that domain, also the accounts to come.", "Um e-mail inteiro, ou @empresa.com para todas as contas desse domínio, inclusive as que vierem."), true);
        Put(_known);
        Heading(Texts.T("Copied without asking", "Copiado sem perguntar"));
        Put(_made);
        Edit(null);
        Fill();
        Dispatcher.UIThread.Post(async () => await Load());
    }

    private async Task Load()
    {
        try
        {
            var a = await Send(new() { Command = "accounts" });
            if (a.Accounts is { } all) _all = all; else if (a.Error is { } why) Fail(why);
            Fill();
        }
        catch (Exception e) when (e is TimeoutException or IOException) { Fail(Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.")); }
    }

    private void Edit(AccountGroup? g)
    {
        _old = g?.Name;
        _title.Text = g is null ? Texts.T("New group", "Novo grupo") : $"{Texts.T("Change", "Mudar")}: {g.Name}";
        (_name.Text, _accounts.Text) = (g?.Name ?? "", string.Join('\n', g?.Accounts ?? []));
    }

    /// <summary>Over the groups that there are now: something else may have changed them.</summary>
    private async Task<Request> With(Func<List<AccountGroup>, List<AccountGroup>> change)
    {
        var x = (await Send(new() { Command = "state" })).State!.Settings;
        x.CopyBetween = change(x.CopyBetween ?? []);
        return new() { Command = "settings", Settings = x };
    }

    protected internal override async Task<(Request, string)> Build()
    {
        var made = new AccountGroup { Name = (_name.Text ?? "").Trim(), Accounts = [.. (_accounts.Text ?? "").Split(['\n', '\r', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)] };
        if (made.Name.Length == 0) throw new ArgumentException(Texts.T("The group needs a name.", "Falta o nome do grupo."));
        if (made.Accounts.Count == 0) throw new ArgumentException(Texts.T("The group needs an account.", "Falta uma conta no grupo."));
        var old = _old;
        return (await With(all =>
        {
            if (old is null && all.Any(g => g.Name.Equals(made.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException(Texts.T("There is a group with this name: change that one.", "Já existe um grupo com esse nome: mude aquele."));
            made.Off = all.FirstOrDefault(g => g.Name == old)?.Off == true;
            return AccountGroup.With(all, made, old);
        }), "");
    }

    protected override bool Shows(Response a) { Edit(null); _ = Load(); return true; }

    private async Task Do(Func<List<AccountGroup>, List<AccountGroup>> change)
    {
        try { if (await Send(await With(change)) is { Ok: false, Error: { } why }) Fail(why); }
        catch (Exception e) when (e is TimeoutException or IOException) { Fail(Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.")); }
        await Load();
    }

    private static TextBlock Quiet(string text) => new() { Text = text, Classes = { "quiet" }, TextTrimming = TextTrimming.None, TextWrapping = TextWrapping.Wrap };
    private static Border Card(Control child) => new() { CornerRadius = new(12), Padding = new(14, 10, 8, 10), Background = Row.Paint("#8A8A94", 0.10), Child = child };

    private void Fill()
    {
        _list.Children.Clear();
        foreach (var g in _all.Groups) _list.Children.Add(Group(g));
        if (_all.Groups.Count == 0) _list.Children.Add(Quiet(Texts.T("No group yet: you are always asked.", "Nenhum grupo ainda: você é sempre perguntado.")));
        var none = _all.Known.Where(k => k.Value.Length == 0).Select(k => k.Key).ToList();
        if (none.Count > 0 && _all.Groups.Count > 0) _list.Children.Add(Quiet($"{Texts.T("In no group, always asked", "Em nenhum grupo, sempre pergunta")}: {string.Join(", ", none)}"));

        _known.Children.Clear();
        foreach (var mail in none)
        {
            var b = new Button { Classes = { "flat" }, Content = $"+ {mail}", Margin = new(0, 0, 6, 4) };
            AutomationProperties.SetName(b, $"{Texts.T("Add", "Adicionar")} {mail}");
            b.Click += (_, _) => { if (!(_accounts.Text ?? "").Split('\n').Contains(mail)) _accounts.Text = $"{_accounts.Text?.TrimEnd()}\n{mail}".TrimStart(); };
            _known.Children.Add(b);
        }

        _made.Children.Clear();
        foreach (var c in _all.Copied.Take(30))
            _made.Children.Add(Card(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = $"{c.From} → {c.To}", TextWrapping = TextWrapping.Wrap }, Quiet($"{c.At.LocalDateTime:dd/MM HH:mm}  ·  {c.Group}  ·  {c.Name}") } }));
        if (_all.Copied.Count == 0) _made.Children.Add(Quiet(Texts.T("Nothing yet.", "Nada ainda.")));
    }

    private Border Group(AccountGroup g)
    {
        Button Small(MaterialIconKind icon, string label, Action act)
        {
            var b = new Button { Classes = { "small" }, Content = new MaterialIcon { Kind = icon } };
            ToolTip.SetTip(b, label);
            AutomationProperties.SetName(b, $"{label}: {g.Name}");
            b.Click += (_, _) => act();
            return b;
        }
        var on = new ToggleSwitch { IsChecked = !g.Off, OnContent = "", OffContent = "", Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(on, $"{Texts.T("On", "Ligado")}: {g.Name}");
        on.IsCheckedChanged += async (_, _) => { var off = on.IsChecked != true; await Do(all => { foreach (var x in all.Where(x => x.Name == g.Name)) x.Off = off; return all; }); };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                on, Small(MaterialIconKind.PencilOutline, Texts.T("Change", "Mudar"), () => { Edit(g); _name.BringIntoView(); _accounts.Focus(); }),
                Small(MaterialIconKind.TrashCanOutline, Texts.T("Remove", "Remover"), async () => { if (_old == g.Name) Edit(null); await Do(all => [.. all.Where(x => x.Name != g.Name)]); }),
            },
        };
        DockPanel.SetDock(right, Dock.Right);
        var here = _all.Known.Where(k => k.Value == g.Name).Select(k => k.Key).ToList();
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = g.Off ? $"{g.Name} ({Texts.T("off: always asks", "desligado: sempre pergunta")})" : g.Name, TextWrapping = TextWrapping.Wrap }, Quiet(string.Join(", ", g.Accounts)),
                Quiet($"{Texts.T("On this computer", "Neste computador")}: {(here.Count > 0 ? string.Join(", ", here) : Texts.T("none", "nenhuma"))}"),
            },
        };
        return Card(new DockPanel { Children = { right, text } });
    }
}
