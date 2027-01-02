using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Accounts of Claude between which a conversation may be copied without asking the owner.</summary>
public sealed partial class AccountGroup
{
    public string Name { get; set; } = "";
    /// <summary>Whole e-mails, or @domain for all the accounts of a company, also the ones to come.</summary>
    public List<string> Accounts { get; set; } = [];
    /// <summary>It is kept, and counts as if it were not there.</summary>
    public bool Off { get; set; }

    /// <summary>Anybody may have an e-mail there: it is not a company.</summary>
    private static readonly HashSet<string> Open = ["gmail.com", "googlemail.com", "outlook.com", "outlook.com.br", "hotmail.com", "hotmail.com.br", "live.com", "msn.com", "icloud.com", "me.com", "mac.com", "yahoo.com",
        "yahoo.com.br", "ymail.com", "aol.com", "proton.me", "protonmail.com", "pm.me", "gmx.com", "gmx.net", "mail.com", "zoho.com", "fastmail.com", "uol.com.br", "bol.com.br", "terra.com.br", "ig.com.br", "globo.com", "r7.com"];

    public override string ToString() => $"{Name}: {string.Join(", ", Accounts)}";

    /// <summary>One group in each line, as "Work: me@example.com, @example.org".</summary>
    public static List<AccountGroup> Read(string text) => [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.IndexOf(':') is > 0 and var at
        ? new AccountGroup { Name = l[..at], Accounts = [.. l[(at + 1)..].Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)] }
        : throw new ArgumentException(Texts.T($"Write the name of the group, two dots and its accounts: {l}", $"Escreva o nome do grupo, dois-pontos e as contas: {l}")))];

    /// <summary>As it is kept, or an error: what is not clear would let a conversation go where nobody said.</summary>
    internal static List<AccountGroup> Clean(IEnumerable<AccountGroup> all)
    {
        var groups = all.Select(g => new AccountGroup { Name = new string([.. g.Name.Where(c => !char.IsControl(c))]).Trim(), Accounts = [.. (g.Accounts ?? []).Select(a => a.Trim().ToLowerInvariant()).Where(a => a.Length > 0).Distinct()], Off = g.Off }).ToList();
        foreach (var g in groups)
        {
            if (g.Name.Length is 0 or > 60) throw new ArgumentException(Texts.T("A group of accounts needs a name of up to 60 letters.", "Um grupo de contas precisa de um nome de até 60 letras."));
            if (g.Accounts.FirstOrDefault(a => !Entry().IsMatch(a)) is { } wrong) throw new ArgumentException(Texts.T($"Use a whole e-mail, or @domain: {wrong}", $"Use um e-mail inteiro, ou @domínio: {wrong}"));
            if (g.Accounts.FirstOrDefault(a => a[0] == '@' && Open.Contains(a[1..])) is { } open) throw new ArgumentException(Texts.T($"Anybody may have an account in {open}: write the whole e-mail.", $"Qualquer pessoa pode ter uma conta em {open}: escreva o e-mail inteiro."));
        }
        if (groups.GroupBy(g => g.Name.ToLowerInvariant()).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new ArgumentException(Texts.T($"There are two groups called {twice.First().Name}.", $"Há dois grupos chamados {twice.First().Name}."));
        if (groups.SelectMany(g => g.Accounts).GroupBy(a => a).FirstOrDefault(a => a.Count() > 1) is { } both) throw new ArgumentException(Texts.T($"{both.Key} is in two groups.", $"{both.Key} está em dois grupos."));
        return [.. groups.Where(g => g.Accounts.Count > 0)];
    }

    /// <summary>These groups with this one in them, in the place of the one that had its name, or the old name of it.</summary>
    public static List<AccountGroup> With(IEnumerable<AccountGroup>? all, AccountGroup made, string? old = null)
    {
        var list = (all ?? []).ToList();
        var at = list.FindIndex(g => g.Name.Equals(old ?? made.Name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) list.Add(made); else list[at] = made;
        return list;
    }

    /// <summary>The group of an e-mail: the one that names it, or else the one of its domain, which is the whole of it.</summary>
    internal static AccountGroup? Of(string email, IReadOnlyList<AccountGroup> groups)
    {
        email = email.ToLowerInvariant();
        return groups.FirstOrDefault(g => g.Accounts.Contains(email)) ?? (email.LastIndexOf('@') is > 0 and var at ? groups.FirstOrDefault(g => g.Accounts.Contains(email[at..])) : null);
    }

    [GeneratedRegex(@"^([a-z0-9._%+'-]+)?@[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+\z")] private static partial Regex Entry();
}

/// <summary>A conversation that was copied to another account without asking.</summary>
public sealed class CopyMade
{
    public DateTimeOffset At { get; set; }
    public string Terminal { get; set; } = "";
    public string Name { get; set; } = "";
    public string Session { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Group { get; set; } = "";
}

/// <summary>The groups, which accounts of this computer are in each one, and what was done.</summary>
public sealed class AccountsView
{
    public List<AccountGroup> Groups { get; set; } = [];
    /// <summary>For each account known here, the name of its group, or nothing.</summary>
    public Dictionary<string, string> Known { get; set; } = [];
    public List<CopyMade> Copied { get; set; } = [];
    /// <summary>Whether who asks may change the groups.</summary>
    public bool May { get; set; }

    internal static AccountsView Of(List<AccountGroup>? groups, List<string> known, List<CopyMade> copied, bool may) =>
        new() { Groups = groups ?? [], Known = known.ToDictionary(k => k, k => AccountGroup.Of(k, groups ?? [])?.Name ?? ""), Copied = copied, May = may };
}

/// <summary>An account as Claude Code writes it: the person, and the organization where it was used.</summary>
internal readonly record struct AccountId(string Person, string Organization);

/// <summary>Whose a conversation is, and which account is signed in now, by what Claude Code keeps on disk. Null where it is not certain.</summary>
internal sealed record AccountFacts(List<string>? Owners, string? Now)
{
    public static AccountFacts Read(IEnumerable<string> conversation, string? configFolder, string? home = null)
    {
        var (signed, known) = Accounts(configFolder, home);
        // Two e-mails for the same account: one of them is old, and it is not known which.
        string? Email(AccountId id) => known.Where(k => k.Id == id).Select(k => k.Email).Distinct().ToList() is [var one] ? one : null;
        var now = signed is { } s ? Email(s.Id) : null;
        // In more than one file, each of them counts, and the last owner is the one of the first.
        var all = conversation.Select(Belonged).Reverse().ToList();
        var owners = all.Any(o => o is not { Count: > 0 }) ? null : all.SelectMany(o => o!).Select(Email).ToList();
        return new(owners is { Count: > 0 } && !owners.Contains(null) ? [.. owners.OfType<string>()] : null, now);
    }

    /// <summary>The e-mails of the accounts of this computer: the ones of cswap, and who is signed in.</summary>
    internal static List<string> Known(string? home = null) => [.. Accounts(null, home).Known.Select(k => k.Email).Distinct().Order()];

    /// <summary>Who is signed in with this folder of settings, and every account that is known here.</summary>
    private static ((AccountId Id, string Email)? Now, List<(AccountId Id, string Email)> Known) Accounts(string? configFolder, string? home)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var swap = Path.Combine(home, ".claude-swap-backup");
        var here = configFolder is { Length: > 0 } ? Path.Combine(configFolder, ".claude.json") : Path.Combine(home, ".claude.json");
        var sessions = Path.Combine(swap, "sessions");
        IEnumerable<string> files = [here, Path.Combine(home, ".claude.json"), .. Directory.Exists(sessions) ? Directory.EnumerateDirectories(sessions).Select(d => Path.Combine(d, ".claude.json")) : []];
        var signed = files.Distinct().Select(SignedIn).ToList();
        return (signed[0], [.. signed.OfType<(AccountId Id, string Email)>(), .. Swapped(Path.Combine(swap, "sequence.json"))]);
    }

    private static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static (AccountId Id, string Email)? SignedIn(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var j = JsonDocument.Parse(Store.ReadShared(file));
            return j.RootElement.TryGetProperty("oauthAccount", out var a) && Str(a, "accountUuid") is { } id && Str(a, "organizationUuid") is { } org && Str(a, "emailAddress") is { } email ? (new(id, org), email.ToLowerInvariant()) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    private static List<(AccountId Id, string Email)> Swapped(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var j = JsonDocument.Parse(Store.ReadShared(file));
            return [.. j.RootElement.GetProperty("accounts").EnumerateObject().Select(a => a.Value).Where(a => Str(a, "uuid") is not null && Str(a, "organizationUuid") is not null && Str(a, "email") is not null)
                .Select(a => (new AccountId(Str(a, "uuid")!, Str(a, "organizationUuid")!), Str(a, "email")!.ToLowerInvariant()))];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return []; }
    }

    /// <summary>Every account that the conversation says it was of, the last one at the end. Null when one of them is not said in full.</summary>
    private static List<AccountId>? Belonged(string file)
    {
        List<AccountId> all = [];
        try
        {
            using var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (r.ReadLine() is { } line)
            {
                if (line.Length > 2000 || !line.Contains("\"session-owner\"")) continue;
                using var j = JsonDocument.Parse(line);
                if (Str(j.RootElement, "type") != "session-owner") continue;
                if (Str(j.RootElement, "accountUuid") is not { } id || Str(j.RootElement, "organizationUuid") is not { } org) return null;
                all.Remove(new(id, org));
                all.Add(new(id, org));
            }
            return all;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Claude Code stops when a conversation of one account is opened in another, and asks twice before it copies it. Between accounts that the owner put in the same group,
/// this answers. In any doubt it does not: the question goes to the owner, as it did before. It never takes the option that is good for the next times.
/// </summary>
internal sealed partial class Copies(Store store)
{
    internal Func<IReadOnlyList<AccountGroup>?> Groups { get; init; } = () => null;
    internal Func<LiveSession, string> Screen { get; init; } = _ => "";
    internal Func<LiveSession, string, int, bool> Choose { get; init; } = (_, _, _) => false;
    internal Func<LiveSession, string> NameOf { get; init; } = l => l.Name ?? l.Folder;
    internal Func<LiveSession, AccountFacts> Facts { get; init; } = _ => new(null, null);
    private readonly Dictionary<int, (DateTime Started, int Times, string? Asked, DateTime At)> _tried = [];
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(1);

    /// <summary>What is on the screen: who began it, when the screen says so, where it would go, and the option that does it.</summary>
    internal sealed record Asked(string? From, string To, int Option);

    /// <summary>Only these two questions, with nothing else in them: an API key, a login that expired or a warning of the organization are read by the owner.</summary>
    internal static Asked? Read(ScreenChoice? c)
    {
        if (c is not { Whole: true, Kind: ChoiceKind.Other }) return null;
        int Only(string label) => c.Options.Count(o => o.Label == label) == 1 && c.Options.FindIndex(o => o.Label == label) is var at && c.Options[at] is { Lasts: false, About.Length: 0 } ? at + 1 : 0;
        if (First().Match(c.Text) is { Success: true } m && Only("Exit Claude Code") > 0 && Only($"Copy to {m.Groups[2].Value} and continue") is > 0 and var copy)
            return new(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant(), copy);
        return Second().Match(c.Text) is { Success: true } n && c.Options.Count == 2 && Only("Go Back") > 0 && Only("Continue") is > 0 and var on ? new(null, n.Groups[1].Value.ToLowerInvariant(), on) : null;
    }

    /// <summary>The group where both accounts are, or why the owner has to say.</summary>
    internal static (AccountGroup? Same, string? From, string Why) Weigh(Asked a, AccountFacts facts, IReadOnlyList<AccountGroup> groups)
    {
        var from = a.From ?? facts.Owners?.LastOrDefault();
        if (facts.Owners is not { Count: > 0 } owners || owners[^1] != from || facts.Now != a.To || from == a.To)
            return (null, from, Texts.T("This computer could not confirm whose the conversation is, or which account is signed in.", "Não deu para confirmar neste computador de quem é a conversa, ou qual conta está ligada."));
        var to = AccountGroup.Of(a.To, groups);
        if (to is null) return (null, from, Texts.T($"{a.To} is in none of your groups of accounts.", $"{a.To} não está em nenhum dos seus grupos de contas."));
        foreach (var owner in owners.AsEnumerable().Reverse())
        {
            var its = AccountGroup.Of(owner, groups);
            if (its is null) return (null, from, Texts.T($"{owner} is in none of your groups of accounts.", $"{owner} não está em nenhum dos seus grupos de contas."));
            if (its.Off) return (null, from, Texts.T($"The group {its.Name} is turned off.", $"O grupo {its.Name} está desligado."));
            if (its != to) return (null, from, Texts.T($"They are of different groups: {its.Name} and {to.Name}.", $"São de grupos diferentes: {its.Name} e {to.Name}."));
        }
        return (to, from, "");
    }

    /// <summary>Answers where it may. Gives the terminals where it did, whose question is not for the owner.</summary>
    internal HashSet<int> Answer(IReadOnlyList<LiveSession> live)
    {
        HashSet<int> done = [];
        foreach (var pid in _tried.Keys.Where(p => !live.Any(l => l.Pid == p && l.Started == _tried[p].Started)).ToList()) _tried.Remove(pid);
        if (Groups() is not { Count: > 0 } groups) return done;
        foreach (var l in live.Where(l => l is { Status: "waiting", Cli: "claude", Remote: null }))
        {
            // One that fails is for the owner, and does not keep the questions of the others waiting.
            try { if (Answer(l, groups)) done.Add(l.Pid); }
            catch (Exception e) { store.LogOnce("copy of a conversation between accounts", e); }
        }
        return done;
    }

    private bool Answer(LiveSession l, IReadOnlyList<AccountGroup> groups)
    {
        // Two steps, and a little more for a screen that changed meanwhile. One that goes round is for the owner.
        var t = _tried.GetValueOrDefault(l.Pid);
        if (t.Times >= 4) return false;
        var c = ScreenChoice.Read(Screen(l));
        // While the owner thinks, the record of the conversation, that may be long, is not read at each round.
        if (Read(c) is not { } a || t.Asked == c!.Print && DateTime.UtcNow - t.At < Again) return false;
        var (same, from, _) = Weigh(a, Facts(l), groups);
        _tried[l.Pid] = (l.Started, t.Times + (same is null ? 0 : 1), same is null ? c.Print : null, DateTime.UtcNow);
        if (same is null) return false;
        var chose = Choose(l, c.Print, a.Option);
        store.Log($"copy of a conversation between accounts, step {(a.From is null ? 2 : 1)} of 2, {(chose ? "answered" : "not answered, the screen changed")}: {l.TrayId ?? $"p{l.Pid}"}, conversation {l.SessionId}, from {from} to {a.To}, both in the group {same.Name}");
        // The first step copies nothing yet.
        if (chose && a.From is null) Keep(new() { At = DateTimeOffset.Now, Terminal = l.TrayId ?? $"p{l.Pid}", Name = NameOf(l), Session = l.SessionId ?? "", From = from!, To = a.To, Group = same.Name });
        return chose;
    }

    private string FileName => store.PathOf("copies.jsonl");

    private void Keep(CopyMade made)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            if (File.Exists(FileName) && new FileInfo(FileName).Length > 1 << 20) File.Move(FileName, FileName + ".old", true);
            File.AppendAllText(FileName, JsonSerializer.Serialize(made, WireJson.Default.CopyMade) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.LogOnce("record of the copies between accounts", e); }
    }

    /// <summary>What was copied without asking, the last one first.</summary>
    internal List<CopyMade> Made(int most = 100)
    {
        List<CopyMade> all = [];
        foreach (var file in new[] { FileName + ".old", FileName }.Where(File.Exists))
            foreach (var line in Store.ReadShared(file).Split('\n').Where(x => x.Length > 1))
                try { if (JsonSerializer.Deserialize(line, WireJson.Default.CopyMade) is { } c) all.Add(c); } catch (JsonException) { /* cut by a power failure */ }
        return [.. all.TakeLast(most).Reverse()];
    }

    /// <summary>For the message to the owner: from which account to which, and why it was not answered here. Null for any other question.</summary>
    internal string? About(LiveSession l, ScreenChoice c)
    {
        if (l is not { Cli: "claude", Remote: null } || Read(c) is not { } a) return null;
        var groups = Groups() ?? [];
        AccountFacts facts;
        try { facts = Facts(l); }
        catch (Exception e) { store.LogOnce("accounts of a conversation", e); facts = new(null, null); }
        var (same, from, why) = Weigh(a, facts, groups);
        var way = from is null ? Texts.T($"To the account {a.To}.", $"Para a conta {a.To}.") : Texts.T($"From the account {from} to the account {a.To}.", $"Da conta {from} para a conta {a.To}.");
        return groups.Count == 0 || same is not null ? way : $"{way} {why}";
    }

    [GeneratedRegex(@"^This session belongs to another account\n+Started as +([^\s@]+@[^\s@]+)\nLogged in as +([^\s@]+@[^\s@]+)\z")] private static partial Regex First();
    [GeneratedRegex(@"^Copy this session to ([^\s@]+@[^\s@?]+)\?\n+Continuing this conversation in a new account shares its[\s\uE000]+history(?:, including the files that Claude read,)?[\s\uE000]+with that[\s\uE000]+account\.\z")] private static partial Regex Second();
}
