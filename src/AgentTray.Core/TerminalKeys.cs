using System.Text;

namespace AgentTray.Core;

public readonly record struct TerminalKey(char Char, ushort Key, uint State);

/// <summary>What a terminal sends when a key is pressed, as the keys that the console of Windows knows. What it does not know is left out, and not typed as text.</summary>
public sealed class TerminalKeys
{
    private const uint Alt = 2, Control = 8, Shift = 16;
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private string _rest = "";

    public List<TerminalKey> Read(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length + 4];
        var s = _rest + new string(chars, 0, _decoder.GetChars(bytes, chars, false));
        _rest = "";
        var r = new List<TerminalKey>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\e') { r.Add(Plain(s[i], 0)); continue; }
            if (i + 1 == s.Length) { r.Add(new('\e', 27, 0)); break; }
            if (s[i + 1] is '[' or 'O')
            {
                var end = i + 2;
                while (end < s.Length && s[end] is < '@' or > '~') end++;
                if (end >= s.Length) { if (s.Length - i < 64) _rest = s[i..]; break; }
                if (Special(s[end], s[(i + 2)..end]) is { } k) r.Add(k);
                i = end;
                continue;
            }
            if (s[i + 1] == '\e') { r.Add(new('\e', 27, 0)); continue; }
            r.Add(Plain(s[++i], Alt));
        }
        return r;
    }

    private static TerminalKey Plain(char c, uint state) => c switch
    {
        '\r' => new('\r', 13, state), '\n' => new('\n', 13, state | Control), '\t' => new('\t', 9, state), '\x7f' => new('\b', 8, state), '\b' => new('\x7f', 8, state | Control), ' ' => new(' ', 32, state),
        '\0' => new('\0', 32, state | Control), < '\x1b' => new(c, (ushort)(c + 64), state | Control), _ => new(c, char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : (ushort)0, state | (char.IsAsciiLetterUpper(c) ? Shift : 0)),
    };

    private static TerminalKey? Special(char last, string numbers)
    {
        var n = numbers.Split(';');
        uint state = 0;
        if (n.Length > 1 && int.TryParse(n[1], out var m) && m is > 1 and < 9) state = ((m - 1 & 1) != 0 ? Shift : 0) | ((m - 1 & 2) != 0 ? Alt : 0) | ((m - 1 & 4) != 0 ? Control : 0);
        ushort key = last switch
        {
            'A' => 38, 'B' => 40, 'C' => 39, 'D' => 37, 'H' => 36, 'F' => 35, 'P' => 112, 'Q' => 113, 'R' => 114, 'S' => 115, 'Z' => 9,
            '~' => n[0] switch { "1" or "7" => 36, "2" => 45, "3" => 46, "4" or "8" => 35, "5" => 33, "6" => 34, "15" => 116, "17" => 117, "18" => 118, "19" => 119, "20" => 120, "21" => 121, "23" => 122, "24" => 123, _ => 0 },
            _ => 0,
        };
        return key == 0 ? null : last == 'Z' ? new('\t', 9, Shift) : new('\0', key, state);
    }
}
