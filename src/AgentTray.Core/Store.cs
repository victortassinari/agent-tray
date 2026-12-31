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

    /// <summary>Reads a file. A broken one, as a power cut may leave it, is set aside, and the copy of the version before it takes its place.</summary>
    public static T Read<T>(string path, JsonTypeInfo<T> type) where T : new()
    {
        if (!File.Exists(path)) return new T();
        try { return JsonSerializer.Deserialize(ReadShared(path), type) ?? new T(); }
        catch (JsonException)
        {
            File.Copy(path, path + ".broken", true);
            try { return File.Exists(path + ".bak") ? JsonSerializer.Deserialize(ReadShared(path + ".bak"), type) ?? new T() : new T(); }
            catch (JsonException) { return new T(); }
        }
    }

    public static void Write<T>(string path, T value, JsonTypeInfo<T> type)
    {
        // The settings of an agent live in a folder of the person, maybe under version control: no copies there.
        if (Path.GetFileName(path) != "agent.json") Keep(path);
        WriteText(path, JsonSerializer.Serialize(value, type));
    }

    /// <summary>Copies the version that is there, unless it is broken: it would take the place of a good one.</summary>
    private static void Keep(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) if (f.ReadByte() is not ('{' or '[')) return;
            File.Copy(path, path + ".bak", true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only a second chance */ }
    }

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

    private static readonly Lock Logging = new();

    /// <summary>Several parts write at the same time, and so may another process: it tries again for a moment, so as not to lose the line.</summary>
    public void Log(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}";
        lock (Logging)
            for (var tries = 1; ; tries++)
                try
                {
                    var path = PathOf("agent-tray.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".old", true);
                    File.AppendAllText(path, line);
                    return;
                }
                catch (IOException) when (tries < 10) { Thread.Sleep(5); }
                catch (IOException) { return; /* the log never stops the work */ }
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
