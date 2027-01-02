using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// A program that waits for a password, a key or a code in a terminal: the cursor is right after its name, or in an empty box below it. What a model wrote above, or a person
/// typed in the box of a CLI, is not one.
/// </summary>
/// <param name="Label">What it asks for, in its own words.</param>
/// <param name="Print">The same for the same field while nothing is typed in it.</param>
internal sealed partial record SecretField(string Label, string Print)
{
    private const string Names = @"(?<![\\/\w.-])(?:password|passphrase|passcode|senha|frase secreta|\bPIN\b|api[ -]?key|chave(?: de api)?|access token|\btoken\b|secret|segredo|one[ -]time|\bOTP\b|\b2FA\b|(?:verification|authentication|authorization|security|login) code|\bcode\b|c[óo]digo)";
    /// <summary>The name of it is the line where the cursor is, as in `bob@host's password:`.</summary>
    [GeneratedRegex("(?:" + Names + @".{0,160}[:：]|\b(?:paste|enter|type|cole|digite)\b.{0,60}" + Names + ".{0,60}>)$", RegexOptions.IgnoreCase)] private static partial Regex Prompt();
    /// <summary>Above an empty box: it says to write it, or is only its name.</summary>
    [GeneratedRegex(@"\b(?:paste|enter|type|provide|insert|cole|digite|informe|insira)\b.{0,60}" + Names + "|^(?:your |sua |seu )?" + Names + @"\s*[:：]?$", RegexOptions.IgnoreCase)] private static partial Regex Title();
    [GeneratedRegex(@"^[\s│┃|]*")] private static partial Regex Left();
    [GeneratedRegex(@"[\s│┃|]*$")] private static partial Regex Right();
    [GeneratedRegex(@"^[❯›>]\s*")] private static partial Regex Mark();

    [GeneratedRegex(@"─{10}")] private static partial Regex Rule();

    private static string Bare(string line) => Right().Replace(Left().Replace(line, ""), "");

    /// <summary>Whether it is worth asking where the cursor is.</summary>
    internal static bool May(string cli, string screen) => Candidate(cli, screen) && screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(20).Any(l => Prompt().IsMatch(Bare(l)) || Title().IsMatch(Bare(l)));
    /// <summary>A question that is known, or the box where the person talks to the CLI, is not one of these.</summary>
    private static bool Candidate(string cli, string screen) => cli == "claude" ? ScreenQuestion.Read(screen) is null && ScreenChoice.Read(screen) is null : ScreenState.Read(cli, screen) is not ("idle" or "working") && ScreenChoice.Read(screen, cli) is null;

    internal static SecretField? Read(string cli, string screen, (int Column, string Above, string Line)? caret)
    {
        if (caret is not var (column, over, raw) || column < 0 || !May(cli, screen)) return null;
        var line = raw.TrimEnd();
        var before = Left().Replace(raw.Length < column ? raw.PadRight(column) : raw[..column], "").TrimEnd();
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        var at = lines.FindLastIndex(l => l == line);
        // The box where a person writes to Claude Code, in any of its lines.
        var box = cli == "claude" ? lines.FindLastIndex(l => l.TrimStart().StartsWith('❯')) : -1;
        if (box > 0 && box <= at && Rule().IsMatch(lines[box - 1]) && lines[at..].Any(Rule().IsMatch)) return null;
        if (before.Length > 0 && !Mark().IsMatch(before))
            // Nothing is typed after the name, and nothing but a footer comes below.
            return Prompt().IsMatch(before) && Bare(line) == before && at >= 0 && lines[(at + 1)..].Count(l => Bare(l).Length > 0) <= 3 ? Made(before, Bare(over)) : null;
        // In a box: empty, or with a hint that leaves the cursor at its start. Claude Code talks in a box like it, and an empty line with a mark is how many shells wait for a command: there only a name in the same line counts.
        if (cli is "claude" or Cli.Shell || at < 0 || Mark().Replace(before, "").Length > 0) return null;
        var hint = Mark().Replace(Bare(line), "");
        if (hint.Length > 0) return Title().IsMatch(hint) ? Made(hint) : null;
        var above = lines[Math.Max(0, at - 8)..at].Select(Bare).Where(l => l.Any(char.IsLetterOrDigit)).TakeLast(3).ToList();
        return above.FindLast(Title().IsMatch) is { } title ? Made(title) : null;
    }

    private static SecretField Made(string label, string above = "") => new(label.TrimEnd(':', '：', '>', ' '), ScreenChoice.PrintOf($"secret\n{ScreenChoice.Bare(above)}\n{ScreenChoice.Bare(label)}"));

    /// <summary>Types the value in the field with this print, and in no other. The value is only in the memory of who types it.</summary>
    internal static Filled Fill(string cli, Func<string> screen, Func<(int Column, string Above, string Line)?> caret, Func<string, bool> type, Func<bool> enter, string print, string value, int pause = 200)
    {
        bool Same() => Read(cli, screen(), caret())?.Print == print;
        if (!Same()) return Filled.No;
        Thread.Sleep(pause);
        var head = caret()?.Line.TrimEnd() ?? "";
        if (!Same() || head.Length == 0) return Filled.No; // someone may have begun to write there
        if (!type(value)) return Filled.Left;
        Thread.Sleep(pause * 2 + Math.Min(value.Length / 4, 2000));
        // The program may have given up in between: a shell would run it, and keep it in its history.
        if (cli == Cli.Shell && !Only(screen(), head, value)) return Filled.Left;
        return enter() ? Filled.Yes : Filled.Left;
    }

    /// <summary>After the question there is nothing but the value, the same mark for each letter, or nothing at all.</summary>
    private static bool Only(string screen, string head, string value)
    {
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        var at = lines.FindLastIndex(l => l.StartsWith(head, StringComparison.Ordinal));
        if (at < 0) return false;
        static string Joined(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        var after = Joined(string.Concat(lines[at..])[head.Length..]);
        return after.Length == 0 || after == Joined(value) || after.Length <= value.Length && !char.IsLetterOrDigit(after[0]) && after.All(c => c == after[0]);
    }
}

/// <summary>What became of a value: nothing was typed, typed with Enter, or it may be there without Enter.</summary>
public enum Filled { No, Yes, Left }

/// <summary>
/// The key of one question: only this program, while it runs, opens what was closed with its public half. The courier closes the answer before writing anything down.
/// </summary>
internal sealed class Seal : IDisposable
{
    private readonly ECDiffieHellman _mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private const int Key = 91, Nonce = 12, Tag = 16;
    private static readonly byte[] Use = Encoding.ASCII.GetBytes("whatsapp-agent-courier sealed 1");
    public string Public => Convert.ToBase64String(_mine.ExportSubjectPublicKeyInfo());

    /// <summary>What was written, and whether the message did not say which question it answers. Null when it was not closed with this key.</summary>
    public (string Text, bool Alone)? Open(string box)
    {
        byte[]? key = null, plain = null;
        try
        {
            var all = Convert.FromBase64String(box);
            if (all.Length <= Key + Nonce + Tag) return null;
            using var theirs = ECDiffieHellman.Create();
            theirs.ImportSubjectPublicKeyInfo(all.AsSpan(0, Key), out _);
            var shared = _mine.DeriveRawSecretAgreement(theirs.PublicKey);
            key = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, all[..Key], Use);
            CryptographicOperations.ZeroMemory(shared);
            plain = new byte[all.Length - Key - Nonce - Tag];
            using var gcm = new AesGcm(key, Tag);
            gcm.Decrypt(all.AsSpan(Key, Nonce), all.AsSpan(Key + Nonce + Tag), all.AsSpan(Key + Nonce, Tag), plain);
            using var j = JsonDocument.Parse(plain);
            return (j.RootElement.GetProperty("text").GetString() ?? "", j.RootElement.TryGetProperty("alone", out var a) && a.ValueKind == JsonValueKind.True);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return null; }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    public void Dispose() => _mine.Dispose();
}
