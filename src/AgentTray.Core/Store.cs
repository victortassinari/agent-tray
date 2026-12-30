using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace AgentTray.Core;

/// <summary>Data folder and atomic JSON files.</summary>
public sealed class Store
{
    public string Folder { get; }
    /// <summary>What happened to each message.</summary>
    public Trail Trail { get; }

    public Store(string? folder = null)
    {
        Folder = folder ?? Environment.GetEnvironmentVariable("AGENT_TRAY_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentTray");
        Directory.CreateDirectory(Folder);
        Trail = new(this);
    }

    public string PathOf(params string[] parts) => Path.Combine([Folder, .. parts]);

    /// <summary>Reads a file. A broken one is set aside, never overwritten in silence.</summary>
    public static T Read<T>(string path, JsonTypeInfo<T> type) where T : new()
    {
        if (!File.Exists(path)) return new T();
        try { return JsonSerializer.Deserialize(ReadShared(path), type) ?? new T(); }
        catch (JsonException)
        {
            File.Copy(path, path + ".broken", true);
            return new T();
        }
    }

    public static void Write<T>(string path, T value, JsonTypeInfo<T> type) => WriteText(path, JsonSerializer.Serialize(value, type));

    public static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(new UTF8Encoding(false).GetBytes(text));
            f.Flush(true);
        }
        File.Move(temp, path, true);
    }

    public static string ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(f);
        return r.ReadToEnd();
    }

    public void Log(string message)
    {
        try
        {
            var path = PathOf("agent-tray.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".old", true);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (IOException) { /* the log never stops the work */ }
    }

    /// <summary>A name that works as a folder: lowercase letters without accents, digits and hyphens.</summary>
    public static string Slug(string name)
    {
        var s = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) s.Append(c);
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && s.Length > 0 && s[^1] != '-') s.Append('-');
        }
        var r = s.ToString().Trim('-');
        return r.Length == 0 ? "item" : r.Length > 40 ? r[..40].Trim('-') : r;
    }

    /// <summary>Short name for a path, different for each path however long.</summary>
    public static string KeyOf(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12];

    public static string NewId() => Guid.NewGuid().ToString("N")[..6];
    public static bool IsId(string s) => s.Length == 6 && s.All(char.IsAsciiHexDigitLower);
}
