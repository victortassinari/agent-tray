using System.Globalization;

namespace AgentTray.Core;

/// <summary>Screen texts: English, and Portuguese when Windows or the settings ask for it.</summary>
public static class Texts
{
    public static bool Portuguese { get; private set; }
    public static void Use(string language) => Portuguese = language == "pt" || language != "en" && CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt";
    public static string T(string en, string pt) => Portuguese ? pt : en;
    /// <summary>Its program is not running: closed, or ended to save memory until someone needs it.</summary>
    public static bool Ended(string status) => status is "closed" or "asleep";
    public static string Status(string s) => s switch
    {
        "working" => T("Working", "Trabalhando"), "waiting" => T("Needs you", "Precisa de você"), "idle" => T("Ready", "Pronto"),
        "closed" => T("Closed", "Fechada"), "asleep" => T("Asleep", "Em espera"), "off" => T("Off", "Desligado"), "error" => T("Problem", "Problema"), _ => s,
    };
}
