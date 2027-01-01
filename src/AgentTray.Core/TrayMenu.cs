using System.Diagnostics;

namespace AgentTray.Core;

/// <summary>One line of the menu of the icon. Without a text it is a separator.</summary>
public sealed record MenuEntry(string Text = "", string Right = "", Request? Request = null, bool Checked = false, bool Enabled = true, List<MenuEntry>? Children = null);

/// <summary>What the icon shows, the same on every system.</summary>
public static class TrayMenu
{
    public const string Window = "window";

    public static List<MenuEntry> Build(StateView view)
    {
        var root = new List<MenuEntry>();
        foreach (var g in view.Settings.Groups)
        {
            var mine = view.Items.Where(i => i.Group == g.Name).ToList();
            var sub = mine.Count == 0 ? [new(Texts.T("Empty", "Vazio"), Enabled: false)] : Items(mine);
            if (g.Browser is { Enabled: true }) sub.AddRange([new(), new($"🌐 {Texts.T("Browser", "Navegador")}", Request: new() { Command = "browser", Id = "group:" + g.Name })]);
            var busy = mine.Count(i => i.Status is "working" or "waiting");
            root.Add(new($"{g.Name}{(busy > 0 ? $"  ● {busy}" : "")}", mine.Count(i => !Texts.Ended(i.Status)).ToString(), Children: sub));
        }
        var loose = view.Items.Where(i => i.Group.Length == 0).ToList();
        if (loose.Count > 0) { if (root.Count > 0) root.Add(new()); root.AddRange(Items(loose)); }
        if (root.Count > 0) root.Add(new());
        root.AddRange([
            new(Texts.T("Open Agent Tray", "Abrir o Agent Tray"), Request: new() { Command = Window }),
            new(Texts.T("Hide all terminals", "Esconder todos os terminais"), Request: new() { Command = "hide-all" }, Enabled: view.Items.Any(i => i is { Kind: "terminal", CanHide: true, Visible: true })),
            new(Texts.T("Quotas of the accounts…", "Cotas das contas…"), Request: new() { Command = Window, Text = "--quotas" }),
            new(Texts.T("New terminal…", "Novo terminal…"), Request: new() { Command = Window, Text = "--new-terminal" }),
            new(Texts.T("New agent…", "Novo agente…"), Request: new() { Command = Window, Text = "--new-agent" }),
            new(),
            new(Texts.T("Quit", "Sair"), Request: new() { Command = "quit" })]);
        return root;
    }

    private static List<MenuEntry> Items(IEnumerable<ItemView> items)
    {
        var r = new List<MenuEntry>();
        foreach (var i in items.OrderBy(i => Texts.Ended(i.Status)).ThenBy(i => i.Name))
        {
            var mark = i.Status switch { "working" => "●", "waiting" or "error" => "▲", "asleep" => "☾", "closed" or "off" => "○", _ => "◦" };
            r.Add(new($"{mark}  {(i.Kind == "agent" ? "🤖 " : "")}{i.Name}", Texts.Status(i.Status), new() { Command = i.Kind == "terminal" && i is { CanHide: true, Visible: true } ? "hide" : "show", Id = i.Id }, i.CanHide && i.Visible));
            if (i.HasBrowser) r.Add(new($"      🌐 {Texts.T("Browser of", "Navegador de")} {i.Name}", Request: new() { Command = "browser", Id = i.Id }));
        }
        return r;
    }

    /// <summary>The text over the icon, and whether something is working or needs the person.</summary>
    public static (string Tip, bool Busy, bool Alert) Summary(StateView view)
    {
        int Count(Func<string, bool> f) => view.Items.Count(i => f(i.Status));
        int working = Count(s => s == "working"), waiting = Count(s => s == "waiting"), bad = Count(s => s == "error");
        var tip = $"Agent Tray\n{Texts.T("Open", "Abertas")}: {Count(s => s != "off" && !Texts.Ended(s))} · {Texts.T("working", "trabalhando")}: {working}";
        if (waiting > 0) tip += $"\n{Texts.T("Need you", "Precisam de você")}: {waiting}";
        if (bad > 0) tip += $"\n{Texts.T("With a problem", "Com problema")}: {bad}";
        return (tip, working > 0, waiting + bad > 0);
    }

    public static void OpenWindow(string? argument = null)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "AgentTray.Window" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        if (File.Exists(exe) && Desktop.Current.HasScreen) Process.Start(exe, argument is null ? [] : [argument])?.Dispose();
    }
}
