using AgentTray.Core;
using AgentTray.Window;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace AgentTray.Window.Tests;

/// <summary>Draws the real window without a screen, with invented data. With AGENT_TRAY_SHOTS set to a folder, keeps the pictures.</summary>
public sealed class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false });

    /// <summary>Away from the Agent Tray of whoever runs the tests.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Apart() => Environment.SetEnvironmentVariable("AGENT_TRAY_HOME", Directory.CreateTempSubdirectory("agent-tray-window-").FullName);

    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));

    private static ItemView Item(string id, string kind, string name, string group, string cli, string? model, string status, string detail, string folder, bool visible = false, int memory = 0, bool browser = false, bool inbox = false, bool saved = true) =>
        new() { Id = id, Kind = kind, Name = name, Group = group, Cli = cli, Model = model, Status = status, Detail = detail, Folder = folder, Saved = saved, Managed = saved, CanHide = true, Visible = visible, MemoryMb = memory, HasBrowser = browser, HasInbox = inbox };

    private static StateView State(string theme, string language) => new()
    {
        Items =
        [
            Item("home", "agent", "Home assistant", "Personal", "claude", "sonnet", "working", "Reading the calendar", "/agents/home", browser: true, inbox: true),
            Item("reviewer", "agent", "Code reviewer", "Shop", "codex", null, "idle", "Reviews every pull request of the shop", "/agents/reviewer"),
            Item("a1b2c3", "terminal", "Shop checkout", "Shop", "claude", "opus", "waiting", "", "/code/shop", memory: 312),
            Item("d4e5f6", "terminal", "Shop API", "Shop", "opencode", null, "working", "", "/code/shop-api", true, 188),
            Item("d0e1f2", "terminal", "Taxes", "Personal", "claude", null, "closed", "", "/documents/taxes"),
            Item("p42", "terminal", "Blog", "", "grok", null, "idle", "", "/code/blog", memory: 141, saved: false),
        ],
        Settings = new() { CourierFolder = "/code/courier", Theme = theme, Language = language, Groups = [new() { Name = "Personal", Color = "#1A73E8" }, new() { Name = "Shop", Color = "#00BFA5", Browser = new() { Enabled = true } }] },
        Clis = ["claude", "codex", "opencode", "grok"], Accounts = ["work", "personal"], CodexAccounts = ["work", "studio"], Hosts = ["build-server"],
    };

    [Fact]
    public Task Says_why_each_terminal_is_open() => On("light", "pt", async (w, s) =>
    {
        foreach (var (id, why) in new[] { ("a1b2c3", "espera uma resposta sua"), ("d4e5f6", "sem uso, fecha em 12 min") }) s.Items.Single(i => i.Id == id).Why = why;
        foreach (var row in w.GetVisualDescendants().OfType<Control>().Select(c => c.DataContext).OfType<Row>().Distinct()) row.Update(row.V);
        await Settle();
        Shot(w, "why-light-pt");
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Aberto: sem uso, fecha em 12 min") == true);
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Aberto: espera uma resposta sua") == true);
    });

    private static async Task On(string theme, string language, Func<MainWindow, StateView, Task> test, double width = 1240, double height = 780) => await Session.Dispatch(async () =>
    {
        var state = State(theme, language);
        Texts.Use(language);
        App.UseTheme(theme);
        var w = new MainWindow(state, null) { Width = width, Height = height };
        w.Show();
        await Settle();
        try { await test(w, state); } finally { w.Close(); }
        return true;
    }, TestContext.Current.CancellationToken);

    private static async Task Settle() { for (var i = 0; i < 3; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); } }

    private static void Shot(TopLevel w, string name)
    {
        using var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("AGENT_TRAY_SHOTS") is { Length: > 0 } folder) { Directory.CreateDirectory(folder); frame.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions()); }
    }

    [Theory, InlineData("dark", "en"), InlineData("light", "pt"), InlineData("light", "en")]
    public Task Shows_every_item(string theme, string language) => On(theme, language, (w, s) =>
    {
        Shot(w, $"main-{theme}-{language}");
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
        Assert.All(s.Items, i => Assert.Contains(i.Name, texts));
        Assert.Contains(language == "pt" ? "Tudo" : "Everything", texts);
        return Task.CompletedTask;
    });

    [Theory, InlineData("phone", 390, 700), InlineData("tablet", 760, 560), InlineData("smallest", 320, 320)]
    public Task Fits_a_small_screen(string name, double width, double height) => On("dark", "pt", async (w, s) =>
    {
        Shot(w, $"small-{name}");
        foreach (var b in w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.FindAncestorOfType<ListBox>() is null))
            Assert.True(new Rect(w.ClientSize).Contains(b.Bounds.TransformToAABB(b.GetVisualParent()!.TransformToVisual(w)!.Value)), b.Name);
        foreach (var d in new FormDialog[] { new TerminalDialog(s, "Shop"), new SettingsDialog(s), new RecentDialog(s, [], null), new RoutesDialog(s, Talks()) })
        {
            _ = w.Dialog(d);
            await Settle();
            Shot(w, $"small-{name}-{d.GetType().Name}");
            foreach (var b in d.GetVisualDescendants().OfType<Button>().Where(b => b.IsDefault || b.IsCancel))
                Assert.True(new Rect(w.ClientSize).Contains(b.Bounds.TransformToAABB(b.GetVisualParent()!.TransformToVisual(w)!.Value)), $"{d.GetType().Name}: {b.Content}");
            d.Done("");
            await Settle();
        }
    }, width, height);

    public static TheoryData<string, string> Dialogs() { var d = new TheoryData<string, string>(); foreach (var n in new[] { "terminal", "session", "agent", "group", "recent", "settings", "routes", "service", "quotas", "computers", "routines", "walls", "accounts" }) { d.Add(n, "dark"); d.Add(n, "light"); } return d; }

    [Theory, MemberData(nameof(Dialogs))]
    public Task Every_dialog_opens_and_escape_closes_it(string name, string theme) => On(theme, theme == "light" ? "pt" : "en", async (w, s) =>
    {
        FormDialog d = name switch
        {
            "terminal" => new TerminalDialog(s, "Shop"), "session" => new SessionDialog(s, s.Items[^1]), "agent" => new AgentDialog(s, null, "Personal"), "group" => new GroupDialog(s, "Shop"),
            "recent" => new RecentDialog(s, [new() { Cli = "claude", Folder = "/code/shop", SessionId = "1", Title = "Fix the checkout", At = DateTimeOffset.Now }, new() { Cli = "claude", Folder = "/code/blog", SessionId = "2", Title = "Write about tests", At = DateTimeOffset.Now }], null),
            "routines" => new RoutinesDialog(s, new() { Id = "shop", Kind = "agent", Name = "Shop", Cli = "claude" }), "quotas" => new QuotasDialog(s), "computers" => new ComputersDialog(s),
            "walls" => new WallsDialog(s, "Shop"), "accounts" => new AccountsDialog(s),
            "routes" => new RoutesDialog(s, Talks()), "service" => new AgentDialog(s, new() { Name = "Front desk", Cli = "claude", Service = new() { Enabled = true } }, "Shop", "front"),
            _ => new SettingsDialog(s),
        };
        var ended = w.Dialog(d);
        await Settle();
        Shot(w, $"{name}-{theme}");
        Assert.True(d.IsEffectivelyVisible);
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Settle();
        Assert.False(d.IsAttachedToVisualTree());
    });

    private static List<ConversationView> Talks() =>
    [
        new() { Account = "phone", Channel = "whatsapp", State = "connected", Alias = "home", Label = "Home", Kind = "group", Agent = "home", Own = true },
        new() { Account = "phone", Channel = "whatsapp", State = "connected", Alias = "shop", Label = "Shop team", Kind = "group", Agent = "reviewer", Permission = "safe" },
        new() { Account = "phone", Channel = "whatsapp", State = "connected", Kind = "others" }, new() { Account = "shop-bot", Channel = "telegram", State = "disconnected", Alias = "ana", Label = "Ana", Kind = "person" },
        new() { Account = "shop-bot", Channel = "telegram", State = "disconnected", Kind = "others" },
    ];

    [Fact]
    public Task Only_the_routes_that_changed_are_sent() => On("dark", "en", async (w, s) =>
    {
        var d = new RoutesDialog(s, Talks());
        _ = w.Dialog(d);
        await Settle();
        Assert.Equal("state", (await d.Build()).Item1.Command);
        var ana = d.GetVisualDescendants().OfType<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Ana");
        ana.SelectedIndex = 1;
        var r = (await d.Build()).Item1.Route!;
        Assert.Equal(("shop-bot", "ana", "home"), (r.Account, r.Conversation, r.Agent));
        d.Done("");
    });

    [Fact]
    public Task The_accounts_are_the_ones_of_the_CLI_that_was_chosen() => On("dark", "en", async (w, s) =>
    {
        var d = new AgentDialog(s, new() { Name = "X", Cli = "codex", Account = "studio" }, null, "x");
        _ = w.Dialog(d);
        await Settle();
        Shot(w, "codex-account");
        ComboBox Named(string name) => d.GetVisualDescendants().OfType<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == name);
        var (cli, account) = (Named("CLI"), Named("Account"));
        List<string> Choices() => [.. account.ItemsSource!.Cast<object>().Select(x => x.ToString()!)];
        Assert.Equal("studio", (await d.Build()).Item1.Agent!.Account);
        Assert.Contains(Choices(), x => x.Contains("studio"));
        cli.SelectedIndex = 0;
        Assert.DoesNotContain(Choices(), x => x.Contains("studio"));
        Assert.Null((await d.Build()).Item1.Agent!.Account); // "work" in one is not "work" in the other
        cli.SelectedIndex = 1;
        Assert.Equal("studio", (await d.Build()).Item1.Agent!.Account);
        d.Done("");
    });

    [Fact]
    public Task A_typed_model_is_kept() => On("dark", "en", async (w, s) =>
    {
        var d = new AgentDialog(s, new() { Name = "X", Cli = "claude", Model = "claude-something-9" }, null, "x");
        _ = w.Dialog(d);
        await Settle();
        Assert.Equal("claude-something-9", (await d.Build()).Item1.Agent!.Model);
        d.Done("");
    });

    [Fact]
    public Task What_an_agent_asks_for_by_itself_is_said_before_saving() => On("dark", "en", async (w, s) =>
    {
        var d = new AgentDialog(s, new() { Name = "X", Cli = "claude" }, null, "x", "agent.json asks for more than you granted: permission (full).");
        _ = w.Dialog(d);
        await Settle();
        Assert.Contains(d.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text?.Contains("more than you granted: permission (full)") == true);
        d.Done("");
    });

    [Fact]
    public Task Where_to_ask_for_approval_is_chosen_with_the_conversations() => On("dark", "en", async (w, s) =>
    {
        var d = new RoutesDialog(s, Talks());
        _ = w.Dialog(d);
        d.Send = _ => Task.FromResult(new Response { State = s });
        await Settle();
        var place = Named<ComboBox>(d, "Where to ask me");
        place.BringIntoView();
        await Settle();
        Shot(w, "approvals-dark");
        Assert.Equal(4, place.ItemCount); // nobody, and the three with a name
        place.SelectedIndex = 1;
        var r = (await d.Build()).Item1;
        Assert.Equal(("settings", "phone", "home"), (r.Command, r.Settings!.Approvals!.Account, r.Settings.Approvals.Conversation));
        s.Settings.Approvals = null;
        d.Done("");
    });

    [Theory, InlineData("dark", "en", 1240, 780), InlineData("light", "pt", 1240, 780), InlineData("dark", "pt", 390, 700)]
    public Task The_groups_of_accounts_are_seen_made_changed_and_turned_off(string theme, string language, double width, double height) => On(theme, language, async (w, s) =>
    {
        var pt = language == "pt";
        s.Settings.CopyBetween = [new() { Name = "Work", Accounts = ["ann@work.example", "bob@work.example"] }, new() { Name = "Bank", Accounts = ["@bank.example"], Off = true }];
        var d = new AccountsDialog(s);
        var ended = w.Dialog(d);
        d.Send = r =>
        {
            Assert.Equal("accounts", r.Command);
            var at = s.Settings.CopyBetween!.FindIndex(g => g.Name == r.Id);
            if (r.Flag) s.Settings.CopyBetween.RemoveAt(at); else if (r.Trust is { } made) { made.Off = s.Settings.CopyBetween[at].Off; s.Settings.CopyBetween[at] = made; } else if (r.Text is not null) s.Settings.CopyBetween[at].Off = r.Text == "off";
            return Task.FromResult(new Response { State = s, Accounts = new()
            {
                Groups = s.Settings.CopyBetween!, May = true, Known = new() { ["ann@work.example"] = "Work", ["bob@work.example"] = "Work", ["me@home.example"] = "", ["z@bank.example"] = "Bank" },
                Copied = [new() { At = DateTimeOffset.Now, From = "ann@work.example", To = "bob@work.example", Group = "Work", Name = "Shop checkout" }],
            } });
        };
        await Settle();
        Shot(w, $"accounts-full-{theme}-{width}");
        var texts = d.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains(pt ? "Em nenhum grupo, sempre pergunta: me@home.example" : "In no group, always asked: me@home.example"));
        Assert.Contains("ann@work.example → bob@work.example", texts);
        Assert.Equal([true, false], d.GetVisualDescendants().OfType<ToggleSwitch>().Select(t => t.IsChecked == true));
        void Press(string name) => d.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        d.GetVisualDescendants().OfType<ToggleSwitch>().First().IsChecked = false;
        await Settle();
        Assert.True(s.Settings.CopyBetween![0].Off);

        Press(pt ? "Mudar: Work" : "Change: Work");
        Press(pt ? "Adicionar me@home.example" : "Add me@home.example");
        Named<TextBox>(d, pt ? "Nome do grupo" : "Name of the group").Text = "Ours";
        await Settle();
        Shot(w, $"accounts-change-{theme}-{width}");
        await d.Send((await d.Build()).Item1);
        Assert.Equal(["Ours", "Bank"], s.Settings.CopyBetween!.Select(g => g.Name));
        Assert.Equal(["ann@work.example", "bob@work.example", "me@home.example"], s.Settings.CopyBetween![0].Accounts);
        Assert.True(s.Settings.CopyBetween![0].Off);

        Press(pt ? "Remover: Bank" : "Remove: Bank");
        await Settle();
        Assert.Equal(["Ours"], s.Settings.CopyBetween!.Select(g => g.Name));
        Named<TextBox>(d, pt ? "Nome do grupo" : "Name of the group").Text = "";
        await Assert.ThrowsAsync<ArgumentException>(d.Build);
        Assert.False(ended.IsCompleted);
        d.Done("");
    }, width, height);

    private static List<QuotaView> Left()
    {
        var now = DateTimeOffset.Now;
        return
        [
            new() { Cli = "claude", Account = "personal", Plan = "Max", Free = 92, LoginEndsAt = now.AddDays(1), Limits = [new() { Window = "5h" }, new() { Window = "7d", Used = 8, ResetsAt = now.AddHours(16) }, new() { Window = "7d", Scope = "Fable", Used = 85, ResetsAt = now.AddHours(16) }] },
            new() { Cli = "claude", Account = "work", Plan = "Team", Active = true, Status = QuotaView.Full, Free = 0, BackAt = now.AddHours(21), Limits = [new() { Window = "7d", Used = 100, ResetsAt = now.AddHours(21) }] },
            new() { Cli = "claude", Account = "old", Plan = "Team", Status = QuotaView.Login },
            new() { Cli = "codex", Account = "studio", Status = QuotaView.Unavailable, Detail = "it did not answer in time" },
            new() { Cli = "agy", Free = 94, Limits = [new() { Window = "7d", Scope = "Gemini", Used = 6, ResetsAt = now.AddDays(3) }] },
            new() { Cli = "opencode", Status = QuotaView.Unsupported },
        ];
    }

    [Theory, InlineData("dark", "en", 1240, 780), InlineData("light", "pt", 1240, 780), InlineData("dark", "pt", 390, 700)]
    public Task The_quotas_stay_open_and_are_read_again(string theme, string language, double width, double height) => On(theme, language, async (w, s) =>
    {
        var asked = new List<bool>();
        var d = new QuotasDialog(s);
        var ended = w.Dialog(d);
        d.Send = r => { asked.Add(r.Flag); return Task.FromResult(new Response { Quotas = Left() }); };
        await Settle();
        Shot(w, $"quotas-full-{theme}-{width}");
        var texts = d.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains("92%"));
        Assert.Contains(language == "pt" ? "Esgotada" : "Full", texts);
        Assert.Contains(texts, t => t.StartsWith(language == "pt" ? "volta " : "back "));
        Assert.Contains(language == "pt" ? "Entrar de novo" : "Sign in again", texts);
        Assert.Contains(texts, t => t.EndsWith(": opencode"));
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Settle();
        Assert.Equal([false, true], asked); // only the second one has to be new
        Assert.False(ended.IsCompleted);
        d.Done("");
    }, width, height);

    [Theory, InlineData("dark", "en", 1240, 780), InlineData("light", "pt", 1240, 780), InlineData("dark", "pt", 390, 700)]
    public Task Routines_are_seen_switched_and_made(string theme, string language, double width, double height) => On(theme, language, async (w, s) =>
    {
        var asked = new List<Request>();
        var d = new RoutinesDialog(s, new() { Id = "aaaaa1", Name = "Shop", Cli = "claude" });
        List<ScheduledTask> all =
        [
            new() { Id = "r1", Agent = "terminal:aaaaa1", Every = 30, From = "09:00", To = "18:00", Days = [1, 2, 3, 4, 5], Text = "See if the site answers", Model = "haiku", Limit = 200000, Ran = DateTime.Now, Outcome = "nothing to say" },
            new() { Id = "r2", Agent = "terminal:aaaaa1", At = "08:00", Days = [0, 1, 2, 3, 4, 5, 6], Text = "Sum up the day before", Off = "owner" }, new() { Id = "r3", Agent = "other", At = "08:00", Text = "Not of this one" },
        ];
        var ended = w.Dialog(d);
        d.Send = r => { asked.Add(r); return Task.FromResult(r.Command == "scheduled" ? new Response { Scheduled = all } : new Response { Id = "r4" }); };
        await Settle();
        Shot(w, $"routines-full-{theme}-{width}");
        var texts = d.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains("See if the site answers", texts);
        Assert.DoesNotContain("Not of this one", texts);
        var on = d.GetVisualDescendants().OfType<ToggleSwitch>().ToList();
        Assert.Equal([true, false], on.Select(x => x.IsChecked == true));
        on[0].IsChecked = false;
        await Settle();
        var off = Assert.Single(asked, r => r.Command == "routine");
        Assert.Equal(("r1", false), (off.Id, off.Flag));
        Named<TextBox>(d, language == "pt" ? "O que fazer" : "What to do").Text = "See the queue";
        Named<TextBox>(d, language == "pt" ? "Faixa de horário, quando repete" : "Hours, when it repeats").Text = "9:00-18:00";
        var made = (await d.Build()).Item1;
        Assert.Equal(("schedule", "daily", "terminal:aaaaa1", "30m", "09:00", "18:00", "See the queue", null), (made.Command, made.Text, made.Schedule!.Agent, made.Schedule.At, made.Schedule.From, made.Schedule.To, made.Schedule.Text, made.Schedule.Model));
        Assert.False(ended.IsCompleted);
        d.Done("");
    }, width, height);

    [Theory, InlineData("dark", "en", 1240, 780), InlineData("light", "pt", 1240, 780), InlineData("dark", "pt", 390, 700)]
    public Task Walls_are_seen_made_and_taken_away(string theme, string language, double width, double height) => On(theme, language, async (w, s) =>
    {
        var pt = language == "pt";
        s.Settings.Walls = [new() { Of = "group:Shop", From = "others", Allow = ["see", "talk"] }, new() { Of = "group:Shop", From = "agent:home", Allow = ["see", "talk", "watch", "meddle"] }, new() { Of = "group:Personal", From = "group:Personal" }];
        Settings? saved = null;
        var d = new WallsDialog(s, "Shop");
        var ended = w.Dialog(d);
        d.Send = r => { if (r.Command == "settings") s.Settings = saved = r.Settings!; return Task.FromResult(new Response { State = s }); };
        await Settle();
        Shot(w, $"walls-full-{theme}-{width}");
        var may = d.GetVisualDescendants().OfType<CheckBox>().ToList();
        Assert.Equal([true, true, false, false], may.Select(c => c.IsChecked == true)); // what counts for the two that are chosen
        may[3].IsChecked = true;
        may[0].IsChecked = false; // who does not see it does nothing with it
        Assert.All(may, c => Assert.False(c.IsChecked));
        may[2].IsChecked = true;
        Assert.True(may[0].IsChecked);
        await d.Send((await d.Build()).Item1);
        Assert.Equal(["see", "watch"], saved!.Walls!.Single(x => x is { Of: "group:Shop", From: "others" }).Allow);
        Assert.Equal(3, saved.Walls!.Count);
        var gone = d.GetVisualDescendants().OfType<Button>().First(b => (Avalonia.Automation.AutomationProperties.GetName(b) ?? "").StartsWith(pt ? "Remover" : "Remove"));
        gone.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Assert.Equal(2, s.Settings.Walls!.Count);
        Assert.False(ended.IsCompleted);
        d.Done("");
    }, width, height);

    private static T Named<T>(FormDialog d, string name) where T : Control => d.GetVisualDescendants().OfType<T>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == name);

    [Fact]
    public Task Models_come_from_the_cli_and_the_default_is_saved() => On("dark", "en", async (w, s) =>
    {
        s.Settings.Models["codex"] = "gpt-old";
        s.Settings.CourierFolder = "";
        var d = new SettingsDialog(s);
        _ = w.Dialog(d);
        d.Send = q => Task.FromResult(new Response { State = s, Models = q.Command == "models" ? [q.Id + "-a", q.Id + "-b"] : null });
        await Settle();
        var claude = Named<ComboBox>(d, "Claude Code");
        Assert.Equal(3, claude.ItemCount);
        claude.SelectedIndex = 2;
        Assert.Equal("gpt-old", Named<ComboBox>(d, "Codex").Text); // it is not on the list, and stays
        await Settle();
        Shot(w, "models-dark");
        var models = (await d.Build()).Item1.Settings!.Models;
        Assert.Equal(("claude-b", "gpt-old", 2), (models["claude"], models["codex"], models.Count));
        d.Done("");
    });

    [Fact]
    public Task A_terminal_can_answer_a_conversation_with_its_own_permission() => On("dark", "en", async (w, s) =>
    {
        var d = new RoutesDialog(s, Talks());
        _ = w.Dialog(d);
        await Settle();
        var ana = Named<ComboBox>(d, "Ana");
        int Warnings() => d.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsVisible && t.Text?.Contains("with all of its permission") == true);
        Assert.Equal(0, Warnings());
        ana.SelectedIndex = ana.ItemCount - 1;
        await Settle();
        Assert.Equal(1, Warnings()); // the others in it command the terminal too
        Assert.DoesNotContain(d.GetVisualDescendants().OfType<ComboBox>(), c => Avalonia.Automation.AutomationProperties.GetName(c) == "Permission: Ana" && c.IsVisible);
        Assert.Equal("terminal:d0e1f2", (await d.Build()).Item1.Route!.Agent);
        d.Done("");
    });

    [Fact]
    public Task The_whole_disk_needs_a_second_click() => On("dark", "en", async (w, s) =>
    {
        var d = new TerminalDialog(s, null);
        _ = w.Dialog(d);
        await Settle();
        Named<TextBox>(d, "Folder").Text = Path.GetPathRoot(Path.GetTempPath());
        await Assert.ThrowsAsync<ArgumentException>(d.Build);
        Assert.Equal("open", (await d.Build()).Item1.Command);
        d.Done("");
    });
}
