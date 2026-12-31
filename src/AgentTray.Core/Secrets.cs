using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Takes out of a text what looks like a password or a key, before it goes to a conversation. The courier checks again, and refuses what is left.</summary>
public static partial class Secrets
{
    /// <summary>Where the screen broke a line in the middle of a word: neither a space, that would end a password, nor lost.</summary>
    internal const char Broken = '\uE000';
    /// <summary>Something that was already taken out. A sign of its own, because anybody can write the words that are shown in its place.</summary>
    internal const char Hidden = '\uE001';
    private const string Names = @"(?:senha|password|passwd|pwd|passphrase|token|secret|segredo|credencia|credential|api[ _-]?key|access[ _-]?key|private[ _-]?key|chave)";

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY[\s\S]*?(-----END [A-Z ]*-----|$)")] private static partial Regex PrivateKey();
    [GeneratedRegex(@"\b(authorization|cookie|x-api-key)[\\""'`]*\s*[:=]\s*[^""'`\n]+", RegexOptions.IgnoreCase)] private static partial Regex Header();
    [GeneratedRegex(@"\b(bearer|basic)\s+[^\s""'`]{6,}", RegexOptions.IgnoreCase)] private static partial Regex Bearer();
    [GeneratedRegex(@"([a-z][a-z0-9+.-]*://)[^\s/@""']+@", RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"([\w.-]*" + Names + @"[\w-]*)[\\""'`]*\s*[:=]\s*(?:""(?:\\.|[^""\\])*""|'[^']*'|[\\""'`]*[^\s""'`&;|,)}\\]+)", RegexOptions.IgnoreCase)] private static partial Regex Named();
    [GeneratedRegex(@"(?<![\w-])(--?(?:[\w-]*" + Names + @"|pass|auth)[\w-]*|sshpass\s+-p)(?:\s+|=)(?:""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase)] private static partial Regex Option();
    /// <summary>Only with a password after the name: "git push -u origin" and "python -u file" say something else.</summary>
    [GeneratedRegex(@"(?<![\w-])(-u|--user)(?:\s+|=)(?:""[^""]*:[^""]*""|'[^']*:[^']*'|[^\s""':]+:\S+)", RegexOptions.IgnoreCase)] private static partial Regex User();
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:sk-|gh[pousr]_|github_pat_|xox[a-z]-|AIza|glpat-|npm_|hf_|[sr]k_(?:live|test)_|AKIA|ASIA|eyJ)[A-Za-z0-9_.\-\uE000]{8,}")] private static partial Regex Known();
    [GeneratedRegex(@"(?<![0-9])[0-9]{8,10}:[A-Za-z0-9_\-\uE000]{30,}")] private static partial Regex Bot();
    [GeneratedRegex(@"[A-Za-z0-9+_=\-\uE000]{32,}|(?<![A-Za-z0-9/+])[A-Za-z0-9/+]{40}(?![A-Za-z0-9/+])")] private static partial Regex Long();
    [GeneratedRegex(@"(?<!\d)\d{3}[. ]?\d{3}[. ]?\d{3}[- ]?\d{2}(?!\d)")] private static partial Regex Cpf();
    [GeneratedRegex(Names, RegexOptions.IgnoreCase)] private static partial Regex Name();

    private static string Mask => Texts.T("(hidden)", "(oculto)");

    /// <summary>Is this the name of something that is not shown?</summary>
    public static bool IsName(string name) => Name().IsMatch(name);

    [GeneratedRegex(@"(?:^|[\\/])(?:\.env(?:\.(?!example|sample|template)[\w.-]+)?|\.(?:npmrc|netrc|pgpass)|id_(?:rsa|dsa|ecdsa|ed25519)|credentials(?:\.\w+)?|secrets?\.\w+|[^\\/]+\.(?:pem|key|pfx|p12|kdbx?))$", RegexOptions.IgnoreCase)] private static partial Regex Keeps();
    /// <summary>Is this a file that is made to keep passwords?</summary>
    public static bool IsFile(string path) => Keeps().IsMatch(path.Trim()) || Keeps().IsMatch(string.Concat(path.Where(c => !char.IsWhiteSpace(c)))); // the screen breaks a long one

    /// <summary>A text from outside, without the two signs that only this program writes.</summary>
    internal static string Unmarked(string text) => text.Replace(Broken, '·').Replace(Hidden, '·');

    public static string Hide(string text) => Hide(text, out _);

    /// <summary><paramref name="hidden"/> is true when something was taken out: whoever reads the result does not know everything that is there.</summary>
    public static string Hide(string text, out bool hidden)
    {
        var any = text.Contains(Hidden);
        var mask = Mask;
        string Put(string before = "", string after = "") { any = true; return before + mask + after; }
        text = PrivateKey().Replace(text, _ => Put());
        text = Address().Replace(text, x => Put(x.Groups[1].Value, "@"));
        text = Header().Replace(text, x => Put(x.Groups[1].Value + " "));
        text = Bearer().Replace(text, x => Put(x.Groups[1].Value + " "));
        // Without the equal sign: the courier takes a name followed by one for a password, whatever comes next.
        text = Named().Replace(text, x => Put(x.Groups[1].Value + " "));
        text = Option().Replace(text, x => Put(x.Groups[1].Value + " "));
        text = User().Replace(text, x => Put(x.Groups[1].Value + " "));
        text = Known().Replace(text, _ => Put());
        text = Bot().Replace(text, _ => Put());
        text = Long().Replace(text, x => x.Value.Any(char.IsAsciiDigit) && (x.Value.Any(char.IsAsciiLetterUpper) && x.Value.Any(char.IsAsciiLetterLower) || x.Value.All(c => char.IsAsciiHexDigit(c) || c == Broken)) ? Put() : x.Value);
        text = Cpf().Replace(text, _ => Put());
        hidden = any;
        return text.Replace(Hidden.ToString(), mask).Replace(Broken, '\n');
    }
}
