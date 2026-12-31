using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What a CLI says when it could not do something, and what a conversation hears about it: never the words of the CLI, which stay in the activity.</summary>
internal static partial class Failures
{
    /// <summary>
    /// The conversation no longer fits in the model, or carries something that makes every request fail: going on with it fails again, and only another
    /// one helps. Needing credits for a larger context is not that.
    /// </summary>
    internal static bool Full(string? error) => error is not null && Overflow().IsMatch(error);

    [GeneratedRegex(@"autocompact is thrashing|(prompt|input|conversation|transcript) is too long|prompt_too_long|context limit reached|context_length_exceeded|maximum context length|context window|exceeds? the context|request too large|dimension limit for many-image|compacted, but ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Overflow();
    [GeneratedRegex(@"(usage|session|weekly|5-hour|opus|sonnet) limit|hit your limit|limit reached|quota|credit balance|usage credits", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Limit();
    [GeneratedRegex(@"/login|not logged in|authenticat|unauthorized|\b401\b|api key|oauth", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Login();
    [GeneratedRegex(@"overloaded|rate.?limit|temporarily|\b(429|500|502|503|529)\b|timed? ?out|connection|network|ECONN|ENOTFOUND", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Service();

    internal static string Late(int minutes) => $"Stopped after {minutes} minutes.";
    [GeneratedRegex(@"^Stopped after (\d+) minutes\.$")] private static partial Regex TooLate();

    internal static string Plain(string error) =>
        Full(error) ? Texts.T("This conversation got too full, and I could not finish this. Part of it may be done. The next message starts clean: ask again in smaller parts, with fewer images or files at a time.",
            "Esta conversa ficou cheia demais, e não consegui terminar isto. Uma parte pode ter sido feita. A próxima mensagem começa do zero: peça de novo em partes menores, com menos imagens ou arquivos por vez.")
        : TooLate().Match(error) is { Success: true } m ? Texts.T($"I stopped: this took more than {m.Groups[1].Value} minutes, which is my limit. Part of it may be done.", $"Parei: isto passou de {m.Groups[1].Value} minutos, que é o meu limite. Uma parte pode ter sido feita.")
        : Limit().IsMatch(error) ? Texts.T("I could not finish: the account I use reached its limit. Ask again later.", "Não consegui terminar: a conta que eu uso chegou ao limite de uso. Peça de novo mais tarde.")
        : Login().IsMatch(error) ? Texts.T("I could not work: the account I use needs a new login on the computer.", "Não consegui trabalhar: a conta que eu uso precisa de um novo login no computador.")
        : Service().IsMatch(error) ? Texts.T("I could not finish: the service I use did not answer. Ask again in a few minutes.", "Não consegui terminar: o serviço que eu uso não respondeu. Peça de novo em alguns minutos.")
        : Texts.T("I could not finish this because of an error. Part of it may be done. The details are in my activity, in Agent Tray.", "Não consegui terminar isto por causa de um erro. Uma parte pode ter sido feita. O detalhe está na minha atividade, no Agent Tray.");
}
