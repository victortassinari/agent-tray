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
    /// <summary>What was spent.</summary>
    public Usage Usage { get; }

    public Store(string? folder = null)
    {
        Folder = folder ?? Environment.GetEnvironmentVariable("AGENT_TRAY_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentTray");
        Directory.CreateDirectory(Folder);
        // What is here is of this person only, whatever the system gives to new files.
        if (!OperatingSystem.IsWindows()) try { File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Trail = new(this);
        Usage = new(this);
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

    /// <summary>
    /// On Windows, a file that an antivirus, a backup or an editor is reading cannot be replaced at that moment: it tries again for up to a second, no more,
    /// because whoever writes holds a lock. If it does not work, the file is as it was, and the caller hears about it.
    /// </summary>
    public static void WriteText(string path, string text, UnixFileMode? mode = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var (temp, made, tries) = (path + ".tmp", false, 1);
        void Insist(Action what)
        {
            for (; ; tries++)
                try { what(); return; }
                // A folder that does not exist, or one in the place of the file, does not go away by waiting.
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not DirectoryNotFoundException && tries < 20 && !Directory.Exists(path)) { Thread.Sleep(50); }
        }
        try
        {
            Insist(() =>
            {
                var how = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
                if (mode is not null && !OperatingSystem.IsWindows()) { how.UnixCreateMode = mode; File.Delete(temp); }
                using var f = new FileStream(temp, how);
                made = true;
                f.Write(new UTF8Encoding(false).GetBytes(text));
                f.Flush(true);
            });
            Insist(() => File.Move(temp, path, true));
        }
        catch
        {
            try { if (made) File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next one writes over it */ }
            throw;
        }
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
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 10) { Thread.Sleep(5); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; /* the log never stops the work */ }
    }

    private readonly Dictionary<string, DateTime> _logged = [];

    /// <summary>For what is tried again every few seconds: the same thing is written once every ten minutes. What nobody expected goes with where it was.</summary>
    internal void LogOnce(string about, Exception e)
    {
        var key = $"{about}: {e.Message}";
        lock (_logged)
        {
            var now = DateTime.UtcNow;
            if (_logged.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
            if (_logged.Count >= 500) _logged.Clear();
            _logged[key] = now;
        }
        Log(e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception ? key : $"{about}: {e}");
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
