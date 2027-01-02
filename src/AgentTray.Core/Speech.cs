using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// The language that the owner speaks in each conversation, Portuguese or English, by the last things they wrote there. Only the language is kept, never the words. What is not clear counts for nothing.
/// </summary>
internal sealed partial class Speech(Store store)
{
    private const int Last = 5;
    private readonly Lock _lock = new();
    private readonly string _file = store.PathOf("speech.json");
    private Dictionary<string, string>? _all;
    private string _heard = "";

    private static readonly HashSet<string> Portuguese = [.. "que não nao uma um para pra com isso isto esse essa você vc voce os as dos das na no nas nos pelo pela sim pode quero faz faça fazer foi está tá ta tem então entao também tambem quando onde qual como mais já ja aqui agora depois por favor obrigado obrigada ele ela eu meu minha seu sua ser são sao vou vai aprovar aprovo negar sempre mas ou se".Split(' ')];
    private static readonly HashSet<string> English = [.. "the is are was were and of to you your it this that these those yes please with for from what when where which how why can could would should will not don't do does did have has i my me we he she they but if or be been at on in an approve deny always thanks want make need no".Split(' ')];
    /// <summary>In both, and so of none.</summary>
    private static readonly HashSet<string> Both = [.. Portuguese.Intersect(English)];

    [GeneratedRegex(@"```[\s\S]*?(?:```|$)|https?://\S+|`[^`]*`")] private static partial Regex Code();
    [GeneratedRegex(@"[\p{L}']+")] private static partial Regex Word();
    /// <summary>The name of a request: then the words may be the ones that a button wrote, in the language of the question.</summary>
    [GeneratedRegex(@"\b[bcdfghjkmnpqrstvwxz]{3}[2-9]\b", RegexOptions.IgnoreCase)] private static partial Regex Called();

    /// <summary>True for Portuguese, false for English, null when it cannot be told.</summary>
    internal static bool? Of(string text)
    {
        if (Called().IsMatch(text)) return null;
        text = Code().Replace(text, " ");
        var words = Word().Matches(text.ToLowerInvariant()).Take(80).Select(w => w.Value).Where(w => !Both.Contains(w)).ToList();
        var pt = words.Count(w => Portuguese.Contains(w) || w.Any(c => "ãõçáéíóúâêôà".Contains(c)));
        var en = words.Count(English.Contains);
        return pt > en * 2 ? true : en > pt * 2 ? false : null;
    }

    private static string Key(string account, string conversation) => $"{account}/{conversation}";
    private Dictionary<string, string> All()
    {
        if (_all is not null) return _all;
        try { _all = Store.Read(_file, FileJson.Default.DictionaryStringString); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { store.LogOnce("the language of a conversation", e); _all = []; }
        return _all;
    }

    internal void Hear(Incoming m)
    {
        if (m.Authority != "owner" || m.Forwarded || m.FromCourier || m.Sealed is not null || Of(m.Words) is not { } pt) return;
        lock (_lock)
        {
            if (_heard == m.Message.Id) return; // by the other listener
            _heard = m.Message.Id;
            var (all, key) = (All(), Key(m.Account, m.Conversation));
            var before = all.GetValueOrDefault(key) ?? "";
            var now = before + (pt ? 'p' : 'e');
            if (now.Length > Last) now = now[^Last..];
            if (now == before) return;
            all[key] = now;
            try { Store.Write(_file, all, FileJson.Default.DictionaryStringString); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.LogOnce("the language of a conversation", e); }
        }
    }

    /// <summary>The one of most of the last messages: one text pasted in another language does not change it. Null before the first.</summary>
    internal bool? In(string account, string conversation)
    {
        lock (_lock) return All().GetValueOrDefault(Key(account, conversation)) is { Length: > 0 } said ? said.Count(c => c == 'p') * 2 is var twice && twice == said.Length ? said[^1] == 'p' : twice > said.Length : null;
    }
}
