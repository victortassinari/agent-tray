using System.Globalization;

namespace AgentTray.Core;

/// <summary>Screen texts: English, and Portuguese when Windows or the settings ask for it.</summary>
public static class Texts
{
    public static bool Portuguese { get; private set; }
    public static void Use(string language) => Portuguese = language == "pt" || language != "en" && CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt";
    public static string T(string en, string pt) => Portuguese ? pt : en;
    public static string Status(string s) => s switch
    {
        "working" => T("Working", "Trabalhando"), "waiting" => T("Needs you", "Precisa de você"), "idle" => T("Ready", "Pronto"),
        "closed" => T("Closed", "Fechada"), "off" => T("Off", "Desligado"), "error" => T("Problem", "Problema"), _ => s,
    };
}
