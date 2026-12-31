using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// A message of a conversation that does not fit in what is typed. All of it goes to a file, which `atray message` also prints, and what is typed is the same JSON with its long texts cut
/// short: who wrote it, what it may ask for and its attachments are always seen. In both it is still JSON, so what someone writes stays inside a text and
/// cannot pass for a field.
/// </summary>
internal static class LongMessage
{
    /// <summary>The CLIs cut a line of a file when it is too long, some at 2000 characters: <see cref="Row"/> is the most one takes with what JSON escapes.</summary>
    private const int Piece = 1000, Row = 1800;

    /// <summary>What goes to the file, and its extension. A long text there is a list of pieces, that joined give the same text.</summary>
    internal static (string Extension, string Text) Whole(string text)
    {
        if (Copy(Line(text), true, (w, s) =>
        {
            if (s.Length <= Piece && Size(s) <= Row) { w.WriteStringValue(s); return; }
            w.WriteStartArray();
            foreach (var p in Pieces(s)) w.WriteStringValue(p);
            w.WriteEndArray();
        }) is { } j) return (".json", j.Json);
        return (".txt", string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(Line).SelectMany(l => l.Length == 0 ? [""] : Pieces(l))));
    }

    /// <summary>What is typed, in one line of at most <paramref name="room"/> characters. Only the texts that are too long lose their end, as little as possible.</summary>
    internal static string Brief(string text, int room)
    {
        text = Line(text);
        for (var most = room; most >= 60; most = most * 3 / 4)
        {
            if (Copy(text, false, (w, s) => w.WriteStringValue(Short(s, most))) is not { } j) break;
            if (j.Before.Length + j.Json.Length <= room) return Line(j.Before + j.Json);
        }
        return Short(text, room);
    }

    internal static List<string> Pieces(string text)
    {
        var r = new List<string>();
        for (var at = 0; at < text.Length;)
        {
            var n = Math.Min(Piece, text.Length - at);
            while (n > 100 && Size(text.Substring(at, n)) > Row) n = n * 3 / 4;
            if (at + n < text.Length)
            {
                // The space stays at the end of its piece: nothing is lost when they are joined.
                if (text.LastIndexOf(' ', at + n - 1, n / 2) is var space and >= 0) n = space + 1 - at;
                else if (char.IsHighSurrogate(text[at + n - 1])) n--;
            }
            r.Add(text.Substring(at, n));
            at += n;
        }
        return r;
    }

    private static string Line(string text) => new(text.Where(c => !char.IsControl(c)).ToArray());
    private static int Size(string text) => JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text).Length;

    /// <summary>At most this long, counting the sign that something is missing.</summary>
    private static string Short(string text, int max) => text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 2]) ? max - 2 : max - 1)].TrimEnd() + "…";

    /// <summary>The same JSON, with each text written by <paramref name="write"/>, and what Agent Tray itself put before it. Null when it is not JSON.</summary>
    private static (string Before, string Json)? Copy(string text, bool indented, Action<Utf8JsonWriter, string> write)
    {
        if (!text.StartsWith('{') && !text.StartsWith("[Agent Tray: ")) return null;
        var tries = 0;
        // The words before it may quote a name with a brace: the message is what is JSON until the end.
        for (var at = text.IndexOf('{'); at >= 0 && tries < 20; at = text.IndexOf('{', at + 1), tries++)
            try
            {
                using var j = JsonDocument.Parse(text.AsMemory(at));
                using var m = new MemoryStream();
                using (var w = new Utf8JsonWriter(m, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = indented })) Put(w, j.RootElement, write);
                return (text[..at], Encoding.UTF8.GetString(m.ToArray()));
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { /* not from here, or with half of a character: then it goes as text */ }
        return null;
    }

    private static void Put(Utf8JsonWriter w, JsonElement e, Action<Utf8JsonWriter, string> write)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in e.EnumerateObject()) { w.WritePropertyName(p.Name); Put(w, p.Value, write); }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var x in e.EnumerateArray()) Put(w, x, write);
                w.WriteEndArray();
                break;
            case JsonValueKind.String: write(w, e.GetString()!); break;
            default: e.WriteTo(w); break;
        }
    }
}
