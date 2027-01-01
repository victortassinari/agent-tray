using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// Claude Code accounts kept by claude-swap (cswap), which runs each one with a folder of its own. A terminal opened through it is reopened
/// through it, with the same account.
/// </summary>
public static partial class Accounts
{
    /// <summary>The account that cswap maps to the folder, without a name.</summary>
    public const string OfFolder = ".";

    private sealed record Known(string Slot, string Email, string? Alias) { public string Name => Alias ?? Email; }

    private static string Root(string? home) => Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude-swap-backup");

    private static List<Known> Read(string? home)
    {
        var file = Path.Combine(Root(home), "sequence.json");
        if (!File.Exists(file)) return [];
        try
        {
            using var j = JsonDocument.Parse(Store.ReadShared(file));
            string? Get(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            return j.RootElement.GetProperty("accounts").EnumerateObject().Where(a => Get(a.Value, "email") is not null).Select(a => new Known(a.Name, Get(a.Value, "email")!, Get(a.Value, "alias"))).ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return []; }
    }

    /// <summary>Names to choose from: the alias of each account, or its e-mail. Empty without cswap.</summary>
    public static List<string> Names(string? home = null) => Programs.Find("cswap") is null ? [] : Read(home).Select(a => a.Name).ToList();

    /// <summary>The name used here for an account that may be said by its place, its e-mail or its alias. Null for the one that cswap maps to a folder: it is not known here.</summary>
    internal static string? NameOf(string account, string? home = null) => account == OfFolder ? null : Read(home).FirstOrDefault(a => a.Slot == account || a.Email == account || a.Alias == account)?.Name ?? account;

    private static (string File, DateTime Written, List<(DateTime At, string From, string To)> List) _switches = ("", default, []);

    /// <summary>The account that Claude Code used by itself at that moment, by the log of cswap. Null when the log does not go that far back, or there is none.</summary>
    internal static string? InUse(DateTimeOffset at, string? home = null)
    {
        var file = Path.Combine(Root(home), "claude-swap.log");
        try
        {
            if (!File.Exists(file)) return null;
            var (known, written) = (_switches, File.GetLastWriteTimeUtc(file));
            if (known.File != file || known.Written != written)
                _switches = known = (file, written, [.. Switch().Matches(Store.ReadShared(file)).Select(m => (DateTime.ParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), m.Groups[2].Value, m.Groups[3].Value))]);
            var slot = known.List.LastOrDefault(s => s.At <= at.LocalDateTime).To;
            return slot is null ? null : Read(home).FirstOrDefault(a => a.Slot == slot)?.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\S* - \w+ - Switched from account (\d+) to (\d+)", RegexOptions.Multiline)] private static partial Regex Switch();

    /// <summary>
    /// The account a terminal was opened with, or null. On Windows cswap stays above Claude Code; on macOS it gives its place to it, and what is
    /// left is the folder of the account.
    /// </summary>
    public static string? Of(string? configFolder, IEnumerable<List<string>> parents, string? home = null)
    {
        foreach (var args in parents)
        {
            var i = args.FindIndex(a => Path.GetFileNameWithoutExtension(a.Replace('\\', '/').Split('/')[^1]) is "cswap" or "claude-swap");
            if (i < 0 || i + 1 >= args.Count || args[i + 1] != "run") continue;
            var name = args.Skip(i + 2).TakeWhile(a => a != "--").FirstOrDefault(a => !a.StartsWith('-'));
            if (name is null) return OfFolder;
            // A number is a place in the list, and places change.
            return Read(home).FirstOrDefault(a => a.Slot == name)?.Name ?? (Valid(name) ? name : null);
        }
        if (!IsFolder(configFolder)) return null;
        var profile = Parts(configFolder)[^1];
        var dash = profile.IndexOf('-');
        if (dash <= 0) return null;
        var (slot, slug) = (profile[..dash], profile[(dash + 1)..]);
        return Read(home).Where(a => NotInName().Replace(a.Email, "_") == slug).OrderBy(a => a.Slot != slot).FirstOrDefault()?.Name;
    }

    private static string[] Parts(string? folder) => (folder ?? "").Replace('\\', '/').TrimEnd('/').Split('/');

    /// <summary>Whether it is the folder that cswap gives to one account.</summary>
    internal static bool IsFolder(string? folder) => Parts(folder) is [.., var root, "sessions", _] && root.Contains("claude-swap");

    /// <summary>The accounts that need the person to sign in again, by the name used here. Empty when cswap cannot say.</summary>
    internal static async Task<List<string>> Expired()
    {
        if (Programs.Find("cswap") is not { } swap) return [];
        using var p = Process.Start(new ProcessStartInfo(swap, ["list", "--json"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true })!;
        p.StandardInput.Close();
        _ = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try { return Expired(await p.StandardOutput.ReadToEndAsync(limit.Token)); }
        catch (Exception e) when (e is OperationCanceledException or JsonException) { try { p.Kill(true); } catch (InvalidOperationException) { } return []; }
    }

    internal static List<string> Expired(string json)
    {
        using var j = JsonDocument.Parse(json);
        string? Get(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        return !j.RootElement.TryGetProperty("accounts", out var all) || all.ValueKind != JsonValueKind.Array ? []
            : [.. all.EnumerateArray().Where(a => Get(a, "usageStatus") == "relogin_required").Select(a => Get(a, "alias") ?? Get(a, "email")).OfType<string>()];
    }

    /// <summary>Whether this CLI can be asked for this account. The ones of Codex are only on this computer.</summary>
    internal static bool Fits(string cli, string account, string? host) => cli switch
    {
        "claude" => Valid(account),
        "codex" => host is null && CodexAccounts.Names().Contains(account),
        _ => false,
    };

    public static bool Valid(string name) => name == OfFolder || Name().IsMatch(name);

    /// <summary>The same program, started through cswap when there is an account.</summary>
    public static (string Exe, List<string> Args) Through(string? account, string cli, string exe, IEnumerable<string> args)
    {
        if (string.IsNullOrEmpty(account)) return (exe, [.. args]);
        if (cli != "claude") throw new InvalidOperationException("Only the accounts of Claude Code go through cswap.");
        if (!Valid(account)) throw new InvalidOperationException($"This account name is not valid: {account}");
        var swap = Programs.Find("cswap") ?? throw new InvalidOperationException("cswap was not found in PATH, and this terminal belongs to one of its accounts.");
        return (swap, [.. Before(account), .. args]);
    }

    internal static IEnumerable<string> Before(string account) => account == OfFolder ? ["run", "--"] : ["run", account, "--"];

    /// <summary>Folders where past conversations may be. cswap shares one by default, but can keep one for each account.</summary>
    internal static IEnumerable<string> Projects(string? home = null)
    {
        var sessions = Path.Combine(Root(home), "sessions");
        return Directory.Exists(sessions) ? Directory.EnumerateDirectories(sessions).Select(d => Path.Combine(d, "projects")).Where(Directory.Exists) : [];
    }

    [GeneratedRegex(@"^\w[\w.@+-]*$")] private static partial Regex Name();
    [GeneratedRegex(@"[^A-Za-z0-9._-]")] private static partial Regex NotInName();
}
