namespace AgentTray.Core;

/// <summary>
/// Accounts of Codex. Each one is a folder of its own, given to Codex in CODEX_HOME, so several work at the same time, and each one keeps its login and its
/// conversations. They are in ~/.codex-accounts, by name; the name of the one that was already in ~/.codex is a link to it. A login is never copied: a copy
/// stops working when the other one is renewed.
/// </summary>
public static class CodexAccounts
{
    internal const string Variable = "CODEX_HOME";
    private const string Folder = ".codex-accounts";
    /// <summary>What is the same in all of them: links, so a change in one is a change in all. Not the login, the conversations, nor the logins of MCP servers.</summary>
    private static readonly string[] Files = ["config.toml", "AGENTS.md", "AGENTS.override.md", "hooks.json"], Folders = ["skills", "prompts", "rules", "plugins"];

    private static string User(string? home) => home ?? Mine;
    /// <summary>Where the folders are; only the tests change it.</summary>
    internal static string Mine { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>The folder that Codex uses by itself.</summary>
    internal static string Default(string? home = null) => Path.Combine(User(home), ".codex");

    private static string Real(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        try { return Path.TrimEndingDirectorySeparator(new DirectoryInfo(folder).ResolveLinkTarget(true)?.FullName ?? folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return folder; }
    }

    private static List<(string Name, string Home)> Read(string? home)
    {
        var root = Path.Combine(User(home), Folder);
        try { return Directory.Exists(root) ? [.. Directory.EnumerateDirectories(root).Select(d => (Name: Path.GetFileName(d), Home: Real(d))).Where(a => Valid(a.Name) && Directory.Exists(a.Home)).OrderBy(a => a.Name)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool Valid(string name) => name != Accounts.OfFolder && Accounts.Valid(name);
    private static bool Same(string a, string b) => a.Equals(b, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public static List<string> Names(string? home = null) => [.. Read(home).Select(a => a.Name)];

    /// <summary>The account of a terminal, by the folder it was opened with, or null when that one has no name.</summary>
    internal static string? Of(string? folder, string? home = null)
    {
        var real = Real(folder is { Length: > 0 } ? folder : Default(home));
        return Read(home).FirstOrDefault(a => Same(a.Home, real)).Name;
    }

    /// <summary>The folder of an account. One that is not there is an error: the work would go to another account without anybody knowing.</summary>
    internal static string HomeOf(string account, string? home = null) => Read(home).FirstOrDefault(a => a.Name == account).Home
        ?? throw new InvalidOperationException($"There is no Codex account called {account} on this computer. Create it with: atray codex-account {account}");

    /// <summary>What to give Codex so that it uses this account; nothing for the one it would use by itself.</summary>
    internal static Dictionary<string, string> Variables(string? account, string? home = null) => string.IsNullOrEmpty(account) ? [] : new() { [Variable] = HomeOf(account, home) };

    /// <summary>Whether two accounts are the same folder, as no account and the name given to ~/.codex.</summary>
    internal static string Key(string? account, string? home = null) => string.IsNullOrEmpty(account) || Read(home).FirstOrDefault(a => a.Name == account).Home is { } h && Same(h, Real(Default(home))) ? "codex" : $"codex {account}";

    /// <summary>Whether it is a folder made here, and not one that the person chose for everything.</summary>
    internal static bool IsFolder(string? folder) => folder is not null && Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder))) == Folder;

    /// <summary>
    /// Makes the folder of an account, or completes one. <paramref name="current"/>: gives this name to the one that is already in ~/.codex. Returns the folder.
    /// </summary>
    public static string Create(string name, bool current, string? home = null)
    {
        if (!Valid(name)) throw new ArgumentException($"This account name is not valid: {name}");
        var (common, own) = (Default(home), Path.Combine(User(home), Folder, name));
        if (OperatingSystem.IsWindows() && own.AsSpan().IndexOfAny("&^%!;") >= 0) throw new ArgumentException($"The folder has a character that a terminal of Windows does not take: {own}");
        var exists = Directory.Exists(own);
        if (current)
        {
            if (!Directory.Exists(common)) throw new ArgumentException($"Codex was not used yet on this computer: {common} does not exist.");
            if (exists && !Same(Real(own), Real(common))) throw new ArgumentException($"{name} is already another account.");
            if (Of(null, home) is { } other && other != name) throw new ArgumentException($"The account in {common} is already called {other}.");
            Directory.CreateDirectory(Path.GetDirectoryName(own)!);
            if (!exists) Link(() => Directory.CreateSymbolicLink(own, common));
            return Real(own);
        }
        if (exists && Same(Real(own), Real(common))) throw new ArgumentException($"{name} is the name of the account in {common}.");
        Directory.CreateDirectory(own);
        foreach (var f in Files.Where(f => File.Exists(Path.Combine(common, f)) && !Path.Exists(Path.Combine(own, f)))) Link(() => File.CreateSymbolicLink(Path.Combine(own, f), Path.Combine(common, f)));
        foreach (var f in Folders.Where(f => Directory.Exists(Path.Combine(common, f)) && !Path.Exists(Path.Combine(own, f)))) Link(() => Directory.CreateSymbolicLink(Path.Combine(own, f), Path.Combine(common, f)));
        return own;
    }

    private static void Link(Action make)
    {
        try { make(); }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Windows did not let a link be made. Turn on Developer Mode in Settings, System, For developers, and run it again. ({e.Message})");
        }
    }
}
