using AgentTray.Core;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace AgentTray.Window;

/// <summary>What agents and terminals may do with each other: one rule at a time, and the ones that there are.</summary>
public sealed class WallsDialog : FormDialog
{
    private readonly StackPanel _list = new() { Spacing = 8, Margin = new(0, 4, 0, 6) };
    private readonly ComboBox _of, _from;
    private readonly CheckBox[] _may;
    private List<Wall> _walls;

    public WallsDialog(StateView? s, string? group) : base(s, Texts.T("Between groups", "Entre grupos"), Texts.T("Save this rule", "Salvar esta regra"), 620)
    {
        OnlyShows();
        _walls = State.Settings.Walls ?? [];
        Note(Texts.T("Choose what the others may do with a group, or with one agent or terminal. Without a rule, whatever their permission lets them. A rule only takes away, and you always see everything.",
            "Escolha o que os outros podem fazer com um grupo, ou com um agente ou terminal só. Sem regra, vale o que a permissão deles deixa. Uma regra só tira acesso, e você sempre vê tudo."));
        var groups = State.Settings.Groups.Select(g => new Choice(Walls.Group + g.Name, $"{Texts.T("Group", "Grupo")}: {g.Name}")).Append(new(Walls.Group, Texts.T("Whatever has no group", "O que não tem grupo"))).ToList();
        var ones = State.Items.Where(i => i.Kind == "agent" || i.Saved).Select(i => new Choice((i.Kind == "agent" ? Walls.Agent : Walls.Terminal) + i.Id, $"{(i.Kind == "agent" ? Texts.T("Agent", "Agente") : Texts.T("Terminal", "Terminal"))}: {i.Name}")).ToList();
        _of = Pick(Texts.T("With whom", "Com quem"), [.. groups, .. ones], Walls.Group + group);
        _from = Pick(Texts.T("Who", "Quem"), [new(Walls.Others, Texts.T("The other groups", "Os outros grupos")), .. groups, .. ones], Walls.Others);
        _may = [.. Labels.Select(l => Check(l, true))];
        for (var n = 0; n < _may.Length; n++)
        {
            var i = n;
            // Who talks to it, or sees what it does, knows that it is there.
            _may[i].IsCheckedChanged += (_, _) => { if (i == 0 && _may[0].IsChecked != true) foreach (var c in _may) c.IsChecked = false; else if (i > 0 && _may[i].IsChecked == true) _may[0].IsChecked = true; };
        }
        foreach (var c in new[] { _of, _from }) c.SelectionChanged += (_, _) => Look();
        Note(Texts.T("It holds in everything that goes through Agent Tray. It is not a wall of the system: an agent that may run any command runs as you, and can still read your files.",
            "Vale em tudo o que passa pelo Agent Tray. Não é uma barreira do sistema: um agente que pode rodar qualquer comando roda como você, e ainda consegue ler os seus arquivos."));
        Put(_list);
        Look();
        Fill();
    }

    private static string[] Labels => [Texts.T("See that it exists", "Ver que existe"), Texts.T("Talk to it", "Conversar com ele"), Texts.T("See what it does and did: screen, answers, history, numbers", "Ver o que faz e o que já fez: tela, respostas, histórico, números"),
        Texts.T("Step in: open, stop, close, edit, schedule", "Intrometer-se: abrir, parar, fechar, editar, agendar")];

    /// <summary>What counts for the two that are chosen now.</summary>
    private void Look()
    {
        var now = _walls.FirstOrDefault(w => w.Of == ValueOf(_of) && w.From == ValueOf(_from)) is { } it ? Walls.Read(it.Allow) : Access.All;
        for (var i = _may.Length - 1; i >= 0; i--) _may[i].IsChecked = now.HasFlag((Access)(1 << i));
    }

    protected internal override async Task<(Request, string)> Build()
    {
        var all = Walls.Write(_may.Select((c, i) => c.IsChecked == true ? (Access)(1 << i) : Access.None).Aggregate((a, b) => a | b));
        return (await With(ValueOf(_of), ValueOf(_from), all), "");
    }

    /// <summary>The settings as they are now, with this rule in them, or without it.</summary>
    private async Task<Request> With(string of, string from, List<string>? allow)
    {
        var x = (await Send(new() { Command = "state" })).State!.Settings;
        _walls = [.. (x.Walls ?? []).Where(w => (w.Of, w.From) != (of, from))];
        if (allow is not null) _walls.Add(new() { Of = of, From = from, Allow = allow });
        x.Walls = _walls;
        return new() { Command = "settings", Settings = x };
    }

    protected override bool Shows(Response a) { Fill(); return true; }

    private string Called(string who) => ((IEnumerable<Choice>)_from.ItemsSource!).FirstOrDefault(c => c.Value == who)?.Label ?? who;

    private void Fill()
    {
        _list.Children.Clear();
        foreach (var w in _walls) _list.Children.Add(Card(w));
        if (_walls.Count == 0) _list.Children.Add(new TextBlock { Text = Texts.T("No rule yet.", "Nenhuma regra ainda."), Classes = { "quiet" } });
    }

    private Border Card(Wall w)
    {
        var may = Walls.Read(w.Allow);
        var said = may == Access.None ? Texts.T("nothing", "nada") : may == Access.All ? Texts.T("everything", "tudo") : string.Join(", ", new[] { Texts.T("see", "ver"), Texts.T("talk", "conversar"), Texts.T("see what it does", "ver o que faz"), Texts.T("step in", "intrometer-se") }.Where((_, i) => may.HasFlag((Access)(1 << i))));
        var title = $"{(w.From == w.Of ? Texts.T("Each other, in the same group", "Uns aos outros, no mesmo grupo") : Called(w.From))} → {Called(w.Of)}";
        Button Small(MaterialIconKind icon, string label, Action act)
        {
            var b = new Button { Classes = { "small" }, Content = new MaterialIcon { Kind = icon } };
            ToolTip.SetTip(b, label);
            AutomationProperties.SetName(b, $"{label}: {title}");
            b.Click += (_, _) => act();
            return b;
        }
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Small(MaterialIconKind.PencilOutline, Texts.T("Change", "Mudar"), () => { Choose(_of, w.Of); Choose(_from, w.From); Look(); }),
                Small(MaterialIconKind.TrashCanOutline, Texts.T("Remove", "Remover"), async () =>
                {
                    try { if (await Send(await With(w.Of, w.From, null)) is { Ok: false, Error: { } why }) Fail(why); }
                    catch (Exception e) when (e is TimeoutException or IOException) { Fail(Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.")); }
                    Look();
                    Fill();
                }),
            },
        };
        DockPanel.SetDock(right, Dock.Right);
        var text = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = $"{Texts.T("May", "Pode")}: {said}", Classes = { "quiet" }, TextTrimming = TextTrimming.None, TextWrapping = TextWrapping.Wrap } } };
        return new Border { CornerRadius = new(12), Padding = new(14, 10, 8, 10), Background = Row.Paint("#8A8A94", 0.10), Child = new DockPanel { Children = { right, text } } };
    }

    private static void Choose(ComboBox c, string value) => c.SelectedItem = ((IEnumerable<Choice>)c.ItemsSource!).FirstOrDefault(x => x.Value == value) ?? c.SelectedItem;
}
