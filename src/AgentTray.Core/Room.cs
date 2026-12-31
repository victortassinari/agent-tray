using System.Globalization;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// How much room a conversation of Claude Code has. It summarizes when it gets near its window, less a reserve. When what comes with every request (rules, tools,
/// skills) and the summary already take most of that, it summarizes at every step and gets nowhere.
/// </summary>
internal sealed class Room(bool fresh, IReadOnlyList<string> args, int prompt)
{
    /// <summary>A window under this is not used. Claude Code takes 100,000, which leaves 67,000: less than many agents need just to begin.</summary>
    internal const long Least = 200_000;
    /// <summary>The window that Claude Code chooses by itself, near this on the models with a million, and never more than the one of the model.</summary>
    internal const long Usual = 400_000;
    /// <summary>What Claude Code keeps free: with 100,000 it summarizes at about 67,000, and with a million, at about 967,000.</summary>
    internal const long Reserve = 33_000;
    private const string Flag = "--autocompact";

    private readonly long _asked = Values(args).Select(v => v.Tokens).LastOrDefault(Usual);
    private string? _model;
    private long _base, _limit;

    /// <summary>The values given to the option, and where each one is. "auto", or what is not a number, is for Claude Code to judge.</summary>
    private static IEnumerable<(int At, bool Joined, long Tokens)> Values(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var joined = args[i].StartsWith(Flag + "=", StringComparison.Ordinal);
            if (!joined && (args[i] != Flag || i + 1 >= args.Count)) continue;
            if (Number(joined ? args[i][(Flag.Length + 1)..] : args[i + 1]) is { } n) yield return (joined ? i : i + 1, joined, n);
        }
    }

    private static long? Number(string text)
    {
        text = text.Trim().Replace("_", "").Replace(",", "");
        var times = text.EndsWith('k') || text.EndsWith('K') ? 1_000 : text.EndsWith('m') || text.EndsWith('M') ? 1_000_000 : 1;
        return decimal.TryParse(times == 1 ? text : text[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n < 1_000_000_000 ? (long)(n * times) : null;
    }

    /// <summary>
    /// The same options, without a window smaller than <see cref="Least"/>: Claude Code then chooses it, which is the usual. <paramref name="small"/>: the one that
    /// was too small, or null.
    /// </summary>
    internal static List<string> Enough(IReadOnlyList<string> args, out long? small)
    {
        List<string> r = [.. args];
        small = null;
        foreach (var (at, joined, tokens) in Values(args).Where(v => v.Tokens < Least).Reverse())
        {
            r.RemoveRange(joined ? at : at - 1, joined ? 1 : 2);
            small ??= tokens;
        }
        return r;
    }

    /// <summary>
    /// Reads one line of the run. It gives how much was taken, and of how much, when that is most of it: in the first request of a new conversation, or in
    /// the first one after a summary.
    /// </summary>
    internal (long Taken, long Of)? Take(JsonElement e)
    {
        static string? Str(JsonElement x, string n) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static long Num(JsonElement x, string n) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var r) ? r : 0;
        switch (Str(e, "type"))
        {
            case "system" when Str(e, "subtype") == "compact_boundary" && e.TryGetProperty("compact_metadata", out var c) && Str(c, "trigger") == "auto":
                _limit = Num(c, "pre_tokens");
                return null;
            case "assistant" when Str(e, "parent_tool_use_id") is null && e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("usage", out var u):
                var now = Num(u, "input_tokens") + Num(u, "cache_read_input_tokens") + Num(u, "cache_creation_input_tokens");
                if (now == 0) return null; // written by the program, not by the model
                var limit = _limit;
                _limit = 0;
                if (fresh && _model is null) (_model, _base) = (Str(m, "model") ?? "", Math.Max(0, now - prompt / 3)); // without the request itself, more or less
                return Most(now, limit);
            case "result" when _base > 0 && _model is { Length: > 0 } && e.TryGetProperty("modelUsage", out var all) && all.ValueKind == JsonValueKind.Object:
                var window = all.EnumerateObject().Where(x => x.Name == _model || x.Name.StartsWith(_model + "[", StringComparison.Ordinal)).Select(x => Num(x.Value, "contextWindow")).FirstOrDefault();
                var taken = _base;
                _base = 0;
                return window == 0 ? null : Most(taken, Math.Min(window, _asked) - Reserve);
            default: return null;
        }
    }

    private static (long, long)? Most(long taken, long of) => of > 0 && taken >= of * 6 / 10 ? (taken, of) : null;

    internal static string Raised(long small) => Texts.T($"--autocompact {small} is too small: the conversation would be summarized at every step. The usual window of Claude Code is used instead. Take the option out of extraArgs.",
        $"--autocompact {small} é pequeno demais: a conversa seria resumida a cada passo. Vale a janela padrão do Claude Code. Tire a opção de extraArgs.");
    internal static string Tight(string name, long taken, long of) => Texts.T(
        $"🧠 {name} has little room to work: what comes with every request takes about {taken / 1000} of the {of / 1000} thousand tokens that fit before its conversation is summarized. It may be slow or not finish. Take away tools, skills or rules that it does not use, and take --autocompact out of extraArgs, if it is there.",
        $"🧠 {name} tem pouco espaço para trabalhar: o que vai em todo pedido ocupa cerca de {taken / 1000} dos {of / 1000} mil tokens que cabem antes de a conversa ser resumida. Pode ficar lento ou não terminar. Tire ferramentas, skills ou regras que ele não usa, e tire o --autocompact de extraArgs, se estiver lá.");
}
