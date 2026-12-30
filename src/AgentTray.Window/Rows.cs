using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using AgentTray.Core;
using MaterialDesignThemes.Wpf;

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
    public string Subtitle => (IsAgent, V.Detail.Length > 0) switch { (true, true) => V.Detail, _ => V.Folder };
    public string Status => V.Queued > 1 ? $"{Texts.Status(V.Status)} · {V.Queued}" : Texts.Status(V.Status);
    public string Meta => string.Join("  ·  ", new[]
    {
        CliLabel(V.Cli), V.Model, V.MemoryMb > 0 ? $"{V.MemoryMb} MB" : null, V.HasInbox ? "WhatsApp" : null,
        V.OpenAtStartup ? Texts.T("Opens at startup", "Abre ao ligar") : null, !V.Saved ? Texts.T("Opened outside", "Aberta por fora") : null,
    }.Where(s => !string.IsNullOrEmpty(s)));
    public Brush StatusBrush => Paint(V.Status switch
    {
        "working" => App.Dark ? "#00BFA5" : "#00796B", "waiting" => App.Dark ? "#FFB300" : "#9A5B00", "error" => App.Dark ? "#FF6E6E" : "#C62828",
        "idle" => App.Dark ? "#7C9CFF" : "#3D5AFE", _ => App.Dark ? "#A0A0AA" : "#5F5F68",
    });
    public Brush StatusBack { get { var b = StatusBrush.Clone(); b.Opacity = 0.16; b.Freeze(); return b; } }
    public bool Busy => V.Status == "working";
    public PackIconKind Icon => IsAgent ? PackIconKind.RobotOutline : PackIconKind.Console;
    public Brush IconBack => Paint(V.Cli switch { "claude" => "#D97757", "codex" => "#10A37F", "opencode" => "#5C6BC0", "grok" => "#546E7A", "qwen" => "#7E57C2", "agy" => "#4285F4", _ => "#78909C" });
    public bool IsWindowOpen => V is { Managed: true, Visible: true } && !IsAgent;
    public PackIconKind MainIcon => IsAgent ? PackIconKind.Console : V.Status == "closed" ? PackIconKind.Play : IsWindowOpen ? PackIconKind.EyeOffOutline : PackIconKind.OpenInNew;
    public string MainTip => IsAgent ? Texts.T("Open the conversation in a terminal", "Abrir a conversa num terminal") : V.Status == "closed" ? Texts.T("Open", "Abrir")
        : IsWindowOpen ? Texts.T("Hide the window; it keeps running", "Esconder a janela; continua rodando") : Texts.T("Show the window", "Mostrar a janela");
    public Visibility BrowserVisible => V.HasBrowser ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SaveVisible => V.Saved ? Visibility.Collapsed : Visibility.Visible;
    public string AutomationName => $"{V.Name}, {Status}";

    public static string CliLabel(string id) => Cli.All.FirstOrDefault(c => c.Id == id)?.Label ?? id;
    public static Brush Paint(string color)
    {
        try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); b.Freeze(); return b; }
        catch (FormatException) { return Brushes.Gray; }
    }
}

public sealed record Section(string? Group, string Label, Brush Dot, int Count, PackIconKind Icon)
{
    public Visibility DotVisible => Group is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IconVisible => Group is { Length: > 0 } ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record Line(ActivityEntry E)
{
    public string When => E.At.LocalDateTime.Date == DateTime.Today ? $"{E.At.LocalDateTime:HH:mm}" : $"{E.At.LocalDateTime:dd/MM HH:mm}";
    public string Text => Said(E.Text).Replace("**", "");
    public HorizontalAlignment Side => E.Kind == "in" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush Back { get { var b = Row.Paint(E.Kind switch { "in" => "#7C4DFF", "error" => "#FF5252", "out" => "#8A8A94", _ => "#00000000" }).Clone(); if (E.Kind is "in" or "out" or "error") b.Opacity = 0.18; return b; } }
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
