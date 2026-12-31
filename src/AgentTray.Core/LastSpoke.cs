using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// Where the owner last spoke to a terminal of Claude Code: at its screen, or from somewhere else, through Agent Tray. Claude Code asks this right before it opens a box
/// of questions, and one that nobody would see does not open. It is read in the record of the conversation, where Claude Code writes who gave each message.
/// </summary>
public static partial class LastSpoke
{
    /// <summary>The settings that Agent Tray gives to Claude Code when it opens a terminal. The name says whose they are.</summary>
    internal const string FileName = "agent-tray-questions.json";

    /// <summary>What Agent Tray types for somebody. Its own notices (a restart, an answer that is missing, a task that ended) also begin with its name, and are nobody speaking.</summary>
    [GeneratedRegex(@"^\s*\[Agent Tray\] (Task \w+ from |Request from |The owner of this computer connected )")] private static partial Regex ForSomebody();

    /// <summary>What Claude Code writes as a message without anybody having said it.</summary>
    private static readonly string[] Nobody = ["<task-notification>", "<agent-message", "<local-command", "<bash-stdout>", "<bash-stderr>", "<system-reminder>", "[Request interrupted", "Another Claude session", "Caveat:"];

    /// <summary>True: from somewhere else. False: at the screen. Null: this line is of nobody.</summary>
    internal static bool? Line(string json)
    {
        try
        {
            using var j = JsonDocument.Parse(json);
            var e = j.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return null;
            bool On(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            if (On("isSidechain") || On("isMeta") || On("isCompactSummary") || On("isVisibleInTranscriptOnly")) return null;
            string? text = null;
            var from = e;
            if (Answers.Str(e, "type") == "attachment" && Answers.Str(e, "attachment", "type") == "queued_command")
            {
                // Read in the middle of a turn.
                from = e.GetProperty("attachment");
                if (Answers.Str(from, "commandMode") is { } mode && mode != "prompt") return null;
                text = Text(from, "prompt");
            }
            else if (Answers.Str(e, "type") == "user" && e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object) text = Text(m, "content");
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (ForSomebody().IsMatch(text)) return true;
            if (text.TrimStart().StartsWith("[Agent Tray")) return null;
            // An older Claude Code does not say who it was.
            if ((Answers.Str(from, "origin", "kind") ?? Answers.Str(e, "origin", "kind")) is { } kind) return kind == "human" ? false : null;
            return Nobody.Any(text.TrimStart().StartsWith) ? null : false;
        }
        catch (JsonException) { return null; } // half of a line, still being written
    }

    /// <summary>The words of a message; what a tool answered has none.</summary>
    private static string? Text(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var c)) return null;
        if (c.ValueKind == JsonValueKind.String) return c.GetString();
        if (c.ValueKind != JsonValueKind.Array) return null;
        var parts = c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList();
        if (parts.Any(x => Answers.Str(x, "type") == "tool_result")) return null;
        var text = string.Join("\n", parts.Select(x => Answers.Str(x, "text")).OfType<string>());
        return text.Length > 0 ? text : parts.Count > 0 ? "(image)" : null;
    }

    /// <summary>The last one who spoke in this record, from its end. Null when nobody is found.</summary>
    internal static bool? In(string file, int block = 1 << 18)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] rest = [];
        for (var at = f.Length; at > 0;)
        {
            var n = (int)Math.Min(block, at);
            var bytes = new byte[n + rest.Length];
            f.Position = at -= n;
            f.ReadExactly(bytes, 0, n);
            rest.CopyTo(bytes, n);
            var end = bytes.Length;
            for (int cut; end > 0 && (cut = Array.LastIndexOf(bytes, (byte)'\n', end - 1)) >= 0; end = cut)
                if (One(bytes.AsSpan(cut + 1, end - cut - 1)) is { } who) return who;
            rest = bytes[..end];
            // A line of many megabytes, as an image: larger steps, so as not to copy it over and over.
            if (rest.Length > block) block *= 2;
        }
        return One(rest);
        static bool? One(ReadOnlySpan<byte> line) => line.IndexOf("\"user\""u8) >= 0 || line.IndexOf("queued_command"u8) >= 0 ? Line(Encoding.UTF8.GetString(line)) : null;
    }

    internal const string Reason = "This box would open on a screen where nobody is: the last message came from somewhere else, through Agent Tray. Write the whole question as text, with the options and the one you recommend, "
        + "and send it as the answer to that message, in the way that the message says. Then end your turn: the answer arrives here.";

    /// <summary>What Claude Code gives before a box, and what it hears back: empty lets it open. In doubt it opens, and after 30 seconds the owner gets it on the phone too.</summary>
    public static string Hook(string input)
    {
        try
        {
            using var j = JsonDocument.Parse(input);
            if (Answers.Str(j.RootElement, "transcript_path") is not { Length: > 0 } file || In(file) is not true) return "";
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
        return new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "deny", ["permissionDecisionReason"] = Reason } }.ToJsonString();
    }

    /// <summary>Writes the settings that make Claude Code ask, and says where they are.</summary>
    internal static string Settings(Store store, string atray)
    {
        var file = store.PathOf(FileName);
        var text = new JsonObject { ["hooks"] = new JsonObject { ["PreToolUse"] = new JsonArray(new JsonObject {
            ["matcher"] = "AskUserQuestion|EnterPlanMode",
            // With args there is no shell in the middle, and a path with spaces needs no quotes.
            ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = atray, ["args"] = new JsonArray("question-box"), ["timeout"] = 10 }) }) } }.ToJsonString();
        if (!File.Exists(file) || Store.ReadShared(file) != text) Store.WriteText(file, text);
        return file;
    }
}
