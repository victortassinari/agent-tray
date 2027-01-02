using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What a Claude Code that is free still has to do by itself: a schedule, a goal. It keeps neither on disk, so both are read from the record of the
/// conversation, and only what is new in it at each time.
/// </summary>
internal sealed partial class Pledges(Func<LiveSession, string?> file)
{
    private sealed class Job { public required string Tool; public string? Id; public required DateTime Until; }

    private sealed class Known
    {
        public required string File;
        public long At;
        public DateTime Last, Wakes;
        public bool Goal;
        public readonly List<Job> Jobs = [];
        public readonly HashSet<string> Seen = [];
    }

    private readonly Dictionary<string, Known> _known = [];
    private readonly Lock _lock = new();

    /// <summary>What it still has to do, or null when there is nothing. <paramref name="readable"/> is false when that cannot be known.</summary>
    internal string? Of(LiveSession l, out bool readable)
    {
        readable = false;
        if (l is not { Cli: "claude", Remote: null, SessionId: { } session }) return null;
        lock (_lock)
            try
            {
                if (!_known.TryGetValue(session, out var k) || !File.Exists(k.File))
                {
                    if (file(l) is not { } f) return null;
                    _known[session] = k = new() { File = f };
                }
                Read(k);
                readable = true;
                var now = DateTime.UtcNow;
                k.Jobs.RemoveAll(j => j.Until < now);
                return k.Jobs.Count > 0 || k.Wakes > now ? "a schedule" : k.Goal ? "a goal" : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// What is new in the record and in the ones of its helpers. Claude Code touches the file of a conversation that nobody uses, and writes its name and its mode there again,
    /// so neither the time of the file nor its size says that it was used: the last line that has a time does.
    /// </summary>
    internal static string Newest(string file)
    {
        var last = "";
        using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            s.Position = Math.Max(0, s.Length - (1 << 20));
            var buffer = new byte[s.Length - s.Position];
            var n = s.ReadAtLeast(buffer, buffer.Length, false);
            foreach (var line in Encoding.UTF8.GetString(buffer, 0, n).Split('\n').Reverse())
            {
                if (!line.Contains("\"timestamp\"", StringComparison.Ordinal)) continue;
                try { using var j = JsonDocument.Parse(line); last = Str(j.RootElement, "timestamp") ?? ""; }
                catch (JsonException) { } // the first one may be cut
                if (last.Length > 0) break;
            }
            if (last.Length == 0) last = $"{s.Length}"; // in doubt, whatever is written counts
        }
        var helpers = Path.ChangeExtension(file, null);
        return Directory.Exists(helpers) ? $"{last}|{new DirectoryInfo(helpers).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)}" : last;
    }

    private static readonly byte[][] Words = [.. new[] { "\"goal_status\"", "\"CronCreate\"", "\"CronDelete\"", "\"ScheduleWakeup\"", "Scheduled " }.Select(Encoding.UTF8.GetBytes)];

    private static void Read(Known k)
    {
        using var s = new FileStream(k.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length < k.At) { k.At = 0; k.Jobs.Clear(); k.Seen.Clear(); (k.Goal, k.Wakes) = (false, default); }
        if (s.Length == k.At) return;
        s.Position = k.At;
        var buffer = new byte[1 << 20];
        for (int have = 0, n; (n = s.Read(buffer, have, buffer.Length - have)) > 0;)
        {
            have += n;
            var start = 0;
            for (int i; (i = buffer.AsSpan(start, have - start).IndexOf((byte)'\n')) >= 0; start += i + 1)
            {
                var line = buffer.AsMemory(start, i);
                if (Words.Any(w => line.Span.IndexOf(w) >= 0) || k.Jobs.Any(x => x.Id is null && line.Span.IndexOf(Encoding.UTF8.GetBytes(x.Tool)) >= 0)) // and what was answered to one that has no number yet
                    try { using var j = JsonDocument.Parse(line); Take(k, j.RootElement); }
                    catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { /* cut by a crash */ }
            }
            k.At += start;
            have -= start;
            buffer.AsSpan(start, have).CopyTo(buffer);
            if (have == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
        }
    }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool? Bool(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private static void Take(Known k, JsonElement e)
    {
        if (Bool(e, "isSidechain") == true) return;
        // Some lines come without the time: they are copies, or close to the one before.
        if (e.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.String && t.TryGetDateTime(out var at)) k.Last = at.ToUniversalTime();
        var made = k.Last == default ? DateTime.UtcNow : k.Last;
        if (e.TryGetProperty("attachment", out var a) && Str(a, "type") == "goal_status") { k.Goal = Bool(a, "met") != true; return; }
        if (!e.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array) return;
        foreach (var b in c.EnumerateArray())
        {
            if (Str(b, "type") == "tool_result")
            {
                if (k.Jobs.FirstOrDefault(j => j.Tool == Str(b, "tool_use_id")) is not { } job) continue;
                if (Bool(b, "is_error") == true) k.Jobs.Remove(job);
                else if (b.TryGetProperty("content", out var said)) job.Id = JobId().Match(said.GetRawText()) is { Success: true } id ? id.Value : null;
                continue;
            }
            if (Str(b, "type") != "tool_use" || Str(b, "id") is not { } tool || !b.TryGetProperty("input", out var input)) continue;
            switch (Str(b, "name"))
            {
                case "CronCreate" when k.Seen.Add(tool):
                    // A recurring one ends by itself after thirty days.
                    k.Jobs.Add(new() { Tool = tool, Until = Bool(input, "recurring") == false ? Next(Str(input, "cron") ?? "", made.ToLocalTime()).ToUniversalTime().AddMinutes(2) : made.AddDays(30) });
                    break;
                case "CronDelete" when k.Seen.Add(tool): k.Jobs.RemoveAll(j => j.Id is not null && j.Id == Str(input, "id")); break;
                case "ScheduleWakeup" when k.Seen.Add(tool):
                    k.Wakes = Bool(input, "stop") == true ? default : made.AddSeconds(input.TryGetProperty("delaySeconds", out var d) && d.TryGetDouble(out var seconds) ? Math.Clamp(seconds, 60, 3600) + 120 : 3720);
                    break;
            }
        }
    }

    [GeneratedRegex(@"\b[0-9a-f]{8}\b")] private static partial Regex JobId();

    // ---------------------------------------------------------------- cron

    /// <summary>The first time a line of cron matches after a moment. One that is not understood counts as a month from then.</summary>
    internal static DateTime Next(string cron, DateTime from)
    {
        var f = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length != 5 || Field(f[0], 0, 59) is not { } minutes || Field(f[1], 0, 23) is not { } hours || Field(f[2], 1, 31) is not { } days || Field(f[3], 1, 12) is not { } months || Field(f[4], 0, 7) is not { } week) return from.AddDays(30);
        if (week.Contains(7)) week.Add(0);
        var start = new DateTime(from.Year, from.Month, from.Day, from.Hour, from.Minute, 0, from.Kind).AddMinutes(1);
        for (var day = start.Date; day < start.Date.AddDays(1500); day = day.AddDays(1))
        {
            if (!months.Contains(day.Month)) continue;
            bool inMonth = days.Contains(day.Day), inWeek = week.Contains((int)day.DayOfWeek);
            // When both are given, either one is enough.
            if (f[2] != "*" && f[4] != "*" ? !inMonth && !inWeek : !inMonth || !inWeek) continue;
            foreach (var h in hours) foreach (var m in minutes) if (day.AddHours(h).AddMinutes(m) is var t && t >= start) return t;
        }
        return from.AddDays(30);
    }

    private static SortedSet<int>? Field(string text, int low, int high)
    {
        var r = new SortedSet<int>();
        foreach (var part in text.Split(','))
        {
            var (range, step) = part.Split('/') is [var x, var y] ? int.TryParse(y, out var n) && n > 0 ? (x, n) : ("", 0) : (part, 1);
            var (a, b) = (low, high);
            if (range != "*")
            {
                var ends = range.Split('-');
                if (ends.Length > 2 || !int.TryParse(ends[0], out a)) return null;
                b = part.Contains('/') && ends.Length == 1 ? high : a;
                if (ends.Length == 2 && !int.TryParse(ends[1], out b)) return null;
            }
            if (a < low || b > high || a > b) return null;
            for (var i = a; i <= b; i += step) r.Add(i);
        }
        return r;
    }
}
