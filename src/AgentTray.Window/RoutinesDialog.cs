using AgentTray.Core;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Material.Icons;
using Material.Icons.Avalonia;

namespace AgentTray.Window;

/// <summary>What an agent or a terminal does by itself: each one with its switch, and the fields for another.</summary>
public sealed class RoutinesDialog : FormDialog
{
    private readonly StackPanel _list = new() { Spacing = 8, Margin = new(0, 0, 0, 14) };
    private readonly string _who;
    private readonly TextBox _when, _hours, _text, _check, _limit;
    private readonly ComboBox _days, _model;
    private readonly string _cli;
    private bool _adds;

    public RoutinesDialog(StateView? s, ItemView of) : base(s, $"{of.Name}: {Texts.T("what it does by itself", "o que faz sozinho")}", Texts.T("Add", "Adicionar"), 620)
    {
        (_who, _cli) = (of.Kind == "agent" ? of.Id : Deliveries.Prefix + of.Id, of.Cli);
        OnlyShows();
        Put(_list);
        _when = Text(Texts.T("When", "Quando"), "30m", Texts.T("A time, as 08:00, or how often, as 30m or every-2h.", "Um horário, como 08:00, ou de quanto em quanto tempo, como 30m ou cada-2h."));
        _hours = Text(Texts.T("Hours, when it repeats", "Faixa de horário, quando repete"), "", Texts.T("As 09:00-18:00. Empty: all day.", "Como 09:00-18:00. Vazio: o dia todo."));
        _days = Pick(Texts.T("Days", "Dias"), [new("daily", Texts.T("Every day", "Todo dia")), new("weekdays", Texts.T("Weekdays", "Dias úteis")), new("sat,sun", Texts.T("Weekends", "Fins de semana"))], "daily", true);
        _text = Text(Texts.T("What to do", "O que fazer"), "", Texts.T("It only speaks when there is something to say.", "Só fala quando houver algo a dizer."), true);
        Choice None(string _) => new("", Texts.T("The one it has", "O que ele usa"));
        _model = Pick(Texts.T("Model", "Modelo"), [None("")], "", true);
        _limit = Text(Texts.T("Tokens in a day", "Tokens por dia"), "", Texts.T("After about that many it stops until tomorrow. Empty: no limit.", "Depois de mais ou menos isso, para até amanhã. Vazio: sem limite."));
        _check = Text(Texts.T("Check before", "Checagem antes"), "", Texts.T("The whole path of a script. When it ends with 0, no model is woken.", "Caminho completo de um script. Se terminar com 0, nenhum modelo é acordado."));
        Dispatcher.UIThread.Post(async () => { Fill(_model, () => _cli, None); await Accept(); });
    }

    protected internal override Task<(Request, string)> Build()
    {
        if (!_adds) return Task.FromResult((new Request { Command = "scheduled" }, ""));
        if ((_text.Text ?? "").Trim().Length == 0) throw new ArgumentException(Texts.T("Say what to do.", "Diga o que fazer."));
        (string From, string To)? hours = (_hours.Text ?? "").Trim() is { Length: > 0 } h ? Agenda.Hours(h) ?? throw new ArgumentException(Texts.T("Write the hours as 09:00-18:00.", "Escreva a faixa como 09:00-18:00.")) : null;
        var limit = 0L;
        if ((_limit.Text ?? "").Trim() is { Length: > 0 } n && !long.TryParse(n, out limit)) throw new ArgumentException(Texts.T("Write the tokens as a number.", "Escreva os tokens como número."));
        var at = (_when.Text ?? "").Trim();
        return Task.FromResult((new Request
        {
            Command = "schedule", Text = ValueOf(_days), Schedule = new()
            {
                Agent = _who, At = Agenda.Minutes(at) is { } every ? every + "m" : at, From = hours?.From, To = hours?.To, Text = _text.Text!, Model = OrNull(ValueOf(_model)), Check = OrNull(_check.Text ?? ""), Limit = limit,
            },
        }, ""));
    }

    protected override bool Shows(Response a)
    {
        if (a.Scheduled is null) { _text.Text = ""; Reload(); return true; } // one was added
        _adds = true;
        _list.Children.Clear();
        foreach (var t in a.Scheduled.Where(t => t.Agent == _who)) _list.Children.Add(Card(t));
        if (_list.Children.Count == 0) _list.Children.Add(new TextBlock { Text = Texts.T("Nothing yet.", "Nada ainda."), Classes = { "quiet" } });
        return true;
    }

    private async void Reload()
    {
        try { Shows(await Send(new() { Command = "scheduled" }) is { Scheduled: not null } r ? r : new() { Scheduled = [] }); }
        catch (Exception e) when (e is TimeoutException or IOException) { /* the next time that it opens */ }
    }

    private async Task Do(Request r)
    {
        try { if (await Send(r) is { Ok: false, Error: { } why }) Fail(why); }
        catch (Exception e) when (e is TimeoutException or IOException) { Fail(Texts.T("Agent Tray is not running.", "O Agent Tray não está ligado.")); }
        Reload();
    }

    private Border Card(ScheduledTask t)
    {
        static TextBlock Quiet(string text) => new() { Text = text, Classes = { "quiet" }, TextTrimming = TextTrimming.None, TextWrapping = TextWrapping.Wrap };
        var on = new ToggleSwitch { IsChecked = t.Off is null, OnContent = "", OffContent = "", Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(on, $"{Texts.T("On", "Ligada")}: {t.Text}");
        on.IsCheckedChanged += async (_, _) => await Do(new() { Command = "routine", Id = t.Id, Flag = on.IsChecked == true });
        var gone = new Button { Classes = { "small" }, Content = new MaterialIcon { Kind = MaterialIconKind.TrashCanOutline } };
        ToolTip.SetTip(gone, Texts.T("Remove", "Remover"));
        AutomationProperties.SetName(gone, $"{Texts.T("Remove", "Remover")}: {t.Text}");
        gone.Click += async (_, _) => await Do(new() { Command = "unschedule", Id = t.Id });
        var right = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { on, gone } };
        DockPanel.SetDock(right, Dock.Right);
        var about = string.Join("  ·  ", new[] { Agenda.When(t), t.Model, t.Check is null ? null : Texts.T("with a check", "com checagem"), t.Limit > 0 ? $"{Agenda.Count(t.Limit)} tokens {Texts.T("a day", "por dia")}" : null,
            t.By is null ? null : Texts.T($"made by {t.ByName}", $"criada por {t.ByName}"), t.Conversation is null ? null : "→ " + t.Conversation }.OfType<string>());
        var text = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis }, Quiet(about) } };
        if (t.Outcome is { Length: > 0 } how) text.Children.Add(Quiet($"{t.Ran:dd/MM HH:mm}: {how}"));
        return new Border { CornerRadius = new(12), Padding = new(14, 10, 8, 10), Background = Row.Paint("#8A8A94", 0.10), Child = new DockPanel { Children = { right, text } } };
    }
}
