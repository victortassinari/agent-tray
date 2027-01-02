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

    private static string Bare(string line) => Right().Replace(Left().Replace(line, ""), "");

    /// <summary>Whether it is worth asking where the cursor is.</summary>
    internal static bool May(string cli, string screen) => Candidate(cli, screen) && screen.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(20).Any(l => Prompt().IsMatch(Bare(l)) || Title().IsMatch(Bare(l)));
    /// <summary>A question that is known, or the box where the person talks to the CLI, is not one of these.</summary>
    private static bool Candidate(string cli, string screen) => cli == "claude" ? ScreenQuestion.Read(screen) is null && ScreenChoice.Read(screen) is null : ScreenState.Read(cli, screen) is not ("idle" or "working") && ScreenChoice.Read(screen, cli) is null;

    internal static SecretField? Read(string cli, string screen, (int Column, string Above, string Line)? caret)
    {
        if (caret is not var (column, _, raw) || column < 0 || !May(cli, screen)) return null;
        var line = raw.TrimEnd();
        var before = Left().Replace(raw.Length < column ? raw.PadRight(column) : raw[..column], "").TrimEnd();
        var lines = screen.Split('\n').Select(l => l.TrimEnd()).ToList();
        var at = lines.FindLastIndex(l => l == line);
        if (before.Length > 0 && !Mark().IsMatch(before))
            // Nothing is typed after the name, and nothing but a footer comes below.
            return Prompt().IsMatch(before) && Bare(line) == before && at >= 0 && lines[(at + 1)..].Count(l => Bare(l).Length > 0) <= 3 ? Made(before) : null;
        // In a box: empty, or with a hint that leaves the cursor at its start. Claude Code talks in a box like it, so there only a name in the same line counts.
        if (cli == "claude" || at < 0 || Mark().Replace(before, "").Length > 0) return null;
        var hint = Mark().Replace(Bare(line), "");
        if (hint.Length > 0) return Title().IsMatch(hint) ? Made(hint) : null;
        var above = lines[Math.Max(0, at - 8)..at].Select(Bare).Where(l => l.Any(char.IsLetterOrDigit)).TakeLast(3).ToList();
        return above.FindLast(Title().IsMatch) is { } title ? Made(title) : null;
    }

    private static SecretField Made(string label) => new(label.TrimEnd(':', '：', '>', ' '), ScreenChoice.PrintOf("secret\n" + ScreenChoice.Bare(label)));

    /// <summary>Types the value in the field with this print, and in no other. The value is only in the memory of who types it.</summary>
    internal static bool Fill(string cli, Func<string> screen, Func<(int Column, string Above, string Line)?> caret, Func<string, bool> type, Func<bool> enter, string print, string value, int pause = 200)
    {
        bool Same() => Read(cli, screen(), caret())?.Print == print;
        if (!Same()) return false;
        Thread.Sleep(pause);
        if (!Same() || !type(value)) return false; // someone may have begun to write there
        Thread.Sleep(pause * 2 + Math.Min(value.Length / 4, 2000));
        return enter();
    }
}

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
