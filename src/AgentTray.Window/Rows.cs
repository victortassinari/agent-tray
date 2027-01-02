using System.ComponentModel;
using AgentTray.Core;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Material.Icons;

namespace AgentTray.Window;

/// <summary>A card. Updated in place, so the list does not flicker nor lose the focus.</summary>
public sealed class Row(ItemView v) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ItemView V { get; private set; } = v;
    public void Update(ItemView v) { V = v; PropertyChanged?.Invoke(this, new(null)); }

    public string Key => V.Kind + V.Id;
    public string Name => V.Name;
    public bool IsAgent => V.Kind == "agent";
    public string Subtitle => (IsAgent, V.Detail.Length > 0) switch { (true, true) => V.Detail, _ => V.Host is null ? V.Folder : $"{V.Host}: {V.Folder}" };
    public string Status => V.Queued > 1 ? $"{Texts.Status(V.Status)} · {V.Queued}" : Texts.Status(V.Status);
    public string Meta => string.Join("  ·  ", new[]
    {
        CliLabel(V.Cli), V.Account == Accounts.OfFolder ? Texts.T("account of the folder", "conta da pasta") : V.Account, V.Model, V.MemoryMb > 0 ? $"{V.MemoryMb} MB" : null, V.HasInbox ? "WhatsApp" : null, V.OpenedBy is { } by ? Texts.T($"Opened by {by}", $"Aberta por {by}") : null,
        V.Task switch { "queued" => Texts.T("Task waiting", "Tarefa na fila"), "working" => Texts.T("On a task", "Numa tarefa"), "asking" => Texts.T("Task stopped at a question", "Tarefa parada numa pergunta"), _ => null },
        V.OpenAtStartup ? Texts.T("Opens at startup", "Abre ao ligar") : null, V is { Saved: true, Why: { Length: > 0 } why } ? Texts.T($"Open: {why}", $"Aberto: {why}") : V is { Kind: "terminal", Saved: true, Hibernates: false } ? Texts.T("Always open", "Sempre aberto") : null, !V.Saved ? Texts.T("Opened outside", "Aberta por fora") : null,
    }.Where(s => !string.IsNullOrEmpty(s)));
    public IBrush StatusBrush => Paint(StatusColor);
    public IBrush StatusBack => Paint(StatusColor, 0.16);
    private string StatusColor => V.Status switch
    {
        "working" => App.Dark ? "#00BFA5" : "#00796B", "waiting" => App.Dark ? "#FFB300" : "#9A5B00", "error" => App.Dark ? "#FF6E6E" : "#C62828",
        "idle" => App.Dark ? "#A8C7FA" : "#0B57D0", _ => App.Dark ? "#A0A0AA" : "#5F5F68",
    };
    public bool Busy => V.Status == "working";
    public MaterialIconKind Icon => IsAgent ? MaterialIconKind.RobotOutline : V.Host is null ? MaterialIconKind.Console : MaterialIconKind.Server;
    public IBrush IconBack => Paint(V.Cli switch { "claude" => "#D97757", "codex" => "#10A37F", "opencode" => "#5F6368", "grok" => "#546E7A", "qwen" => "#00838F", "agy" => "#4285F4", _ => "#78909C" });
    public bool IsWindowOpen => V is { CanHide: true, Visible: true } && !IsAgent;
    public MaterialIconKind MainIcon => IsAgent ? MaterialIconKind.Console : Texts.Ended(V.Status) ? MaterialIconKind.Play : IsWindowOpen ? MaterialIconKind.EyeOffOutline : MaterialIconKind.OpenInNew;
    public string MainTip => IsAgent ? Texts.T("Open the conversation in a terminal", "Abrir a conversa num terminal") : Texts.Ended(V.Status) ? Texts.T("Open", "Abrir")
        : IsWindowOpen ? (V.Managed ? Texts.T("Hide the window; it keeps running", "Esconder a janela; continua rodando") : Texts.T("Hide its window, with the other tabs; everything keeps running", "Esconder a janela dele, com as outras abas; tudo continua rodando")) : Texts.T("Show the window", "Mostrar a janela");
    public string AutomationName => $"{V.Name}, {Status}";

    public static string CliLabel(string id) => id == Cli.Shell ? "Shell" : Cli.All.FirstOrDefault(c => c.Id == id)?.Label ?? id;
    public static IBrush Paint(string color, double opacity = 1) => Color.TryParse(color, out var c) ? new ImmutableSolidColorBrush(c, opacity) : Brushes.Gray;
}

public sealed record Section(string? Group, string Label, IBrush Dot, int Count, MaterialIconKind Icon)
{
    public bool IsGroup => Group is { Length: > 0 };
}

public sealed record Line(ActivityEntry E)
{
    public string When => E.At.LocalDateTime.Date == DateTime.Today ? $"{E.At.LocalDateTime:HH:mm}" : $"{E.At.LocalDateTime:dd/MM HH:mm}";
    public string Text => Said(E.Text).Replace("**", "");
    public HorizontalAlignment Side => E.Kind == "in" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public IBrush Back => E.Kind switch { "in" => Row.Paint("#1A73E8", 0.18), "error" => Row.Paint("#FF5252", 0.18), "out" => Row.Paint("#8A8A94", 0.18), _ => Brushes.Transparent };
    public double Size => E.Kind is "tool" or "info" ? 11.5 : 13;

    /// <summary>A WhatsApp message arrives as JSON for the agent; a person wants to see who said what.</summary>
    private static string Said(string text) => string.Join("\n", text.Split('\n').Select(l =>
    {
        if (!l.StartsWith("{\"id\"")) return l;
        try
        {
            using var j = System.Text.Json.JsonDocument.Parse(l);
            var from = j.RootElement.TryGetProperty("from", out var f) ? f.GetString() : null;
            var said = j.RootElement.GetProperty("text").GetString();
            if (string.IsNullOrWhiteSpace(said) && j.RootElement.TryGetProperty("attachments", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Array)
                said = string.Join("\n", files.EnumerateArray().Select(x => x.TryGetProperty("transcript", out var t) ? "🎤 " + t.GetString() : null).Where(x => x is not null));
            if (string.IsNullOrWhiteSpace(said)) said = Texts.T("(file or audio)", "(arquivo ou áudio)");
            return $"{from}: {said}";
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { return l; }
    }));
}
