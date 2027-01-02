using System.Globalization;

namespace AgentTray.Core;

/// <summary>Screen texts: English, and Portuguese when Windows or the settings ask for it.</summary>
public static class Texts
{
    private static bool _portuguese;
    private static readonly AsyncLocal<bool?> _spoken = new();
    public static bool Portuguese => _spoken.Value ?? _portuguese;
    public static void Use(string language) => _portuguese = language == "pt" || language != "en" && CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt";
    /// <summary>What is said from here on, until it is disposed, is in the language that the person speaks in a conversation, and not in the one of the settings. Null: the one of the settings.</summary>
    internal static IDisposable Spoken(bool? portuguese) { var before = _spoken.Value; _spoken.Value = portuguese; return new Back(before); }
    private sealed class Back(bool? before) : IDisposable { public void Dispose() => _spoken.Value = before; }
    public static string T(string en, string pt) => Portuguese ? pt : en;
    /// <summary>Its program is not running: closed, or ended to save memory until someone needs it.</summary>
    public static bool Ended(string status) => status is "closed" or "asleep";
    public static string Status(string s) => s switch
    {
        "working" => T("Working", "Trabalhando"), "waiting" => T("Needs you", "Precisa de você"), "idle" => T("Ready", "Pronto"),
        "closed" => T("Closed", "Fechada"), "asleep" => T("Asleep", "Em espera"), "off" => T("Off", "Desligado"), "error" => T("Problem", "Problema"), _ => s,
    };
}
