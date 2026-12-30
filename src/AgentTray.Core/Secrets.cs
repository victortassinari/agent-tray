using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>Takes out of a text what looks like a password or a key, before it goes to a conversation. The courier checks again, and refuses what is left.</summary>
public static partial class Secrets
{
    /// <summary>Where the screen broke a line in the middle of a word: neither a space, that would end a password, nor lost.</summary>
    internal const char Broken = '\uE000';
    private const string Names = @"(?:senha|password|passwd|pwd|passphrase|token|secret|segredo|credencia|credential|api[ _-]?key|access[ _-]?key|private[ _-]?key|chave)";

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY[\s\S]*?(-----END [A-Z ]*-----|$)")] private static partial Regex PrivateKey();
    [GeneratedRegex(@"\b(authorization|cookie|x-api-key)[\\""'`]*\s*[:=]\s*[^""'`\n]+", RegexOptions.IgnoreCase)] private static partial Regex Header();
    [GeneratedRegex(@"\b(bearer|basic)\s+[^\s""'`]{6,}", RegexOptions.IgnoreCase)] private static partial Regex Bearer();
    [GeneratedRegex(@"([a-z][a-z0-9+.-]*://)[^\s/@""']+@", RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"([\w.-]*" + Names + @"[\w-]*)[\\""'`]*\s*[:=]\s*(?:""(?:\\.|[^""\\])*""|'[^']*'|[\\""'`]*[^\s""'`&;|,)}\\]+)", RegexOptions.IgnoreCase)] private static partial Regex Named();
    [GeneratedRegex(@"(?<![\w-])(--?(?:[\w-]*" + Names + @"|pass|auth)[\w-]*|-u|--user|sshpass\s+-p)(?:\s+|=)(?:""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase)] private static partial Regex Option();
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:sk-|gh[pousr]_|github_pat_|xox[a-z]-|AIza|glpat-|npm_|hf_|[sr]k_(?:live|test)_|AKIA|ASIA|eyJ)[A-Za-z0-9_.\-\uE000]{8,}")] private static partial Regex Known();
    [GeneratedRegex(@"(?<![0-9])[0-9]{8,10}:[A-Za-z0-9_\-\uE000]{30,}")] private static partial Regex Bot();
    [GeneratedRegex(@"[A-Za-z0-9+_=\-\uE000]{32,}|(?<![A-Za-z0-9/+])[A-Za-z0-9/+]{40}(?![A-Za-z0-9/+])")] private static partial Regex Long();
    [GeneratedRegex(@"(?<!\d)\d{3}[. ]?\d{3}[. ]?\d{3}[- ]?\d{2}(?!\d)")] private static partial Regex Cpf();
    [GeneratedRegex(Names, RegexOptions.IgnoreCase)] private static partial Regex Name();

    private static string Mask => Texts.T("(hidden)", "(oculto)");

    /// <summary>Is this the name of something that is not shown?</summary>
    public static bool IsName(string name) => Name().IsMatch(name);

    public static string Hide(string text)
    {
        var m = Mask;
        text = PrivateKey().Replace(text, m);
        text = Address().Replace(text, x => x.Groups[1].Value + m + "@");
        text = Header().Replace(text, x => $"{x.Groups[1].Value} {m}");
        text = Bearer().Replace(text, x => $"{x.Groups[1].Value} {m}");
        // Without the equal sign: the courier takes a name followed by one for a password, whatever comes next.
        text = Named().Replace(text, x => $"{x.Groups[1].Value} {m}");
        text = Option().Replace(text, x => $"{x.Groups[1].Value} {m}");
        text = Known().Replace(text, m);
        text = Bot().Replace(text, m);
        text = Long().Replace(text, x => x.Value.Any(char.IsAsciiDigit) && (x.Value.Any(char.IsAsciiLetterUpper) && x.Value.Any(char.IsAsciiLetterLower) || x.Value.All(c => char.IsAsciiHexDigit(c) || c == Broken)) ? m : x.Value);
        text = Cpf().Replace(text, m);
        return text.Replace(Broken, '\n');
    }
}
