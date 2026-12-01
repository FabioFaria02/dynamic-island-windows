using System.Globalization;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>Times of day written by hand: "22:00" to "08:00" (over midnight too), or "07:30-09:30, 17:00-19:00".</summary>
public static class TimeWindows
{
    /// <summary>"18:30", "18h30", "18h", "18" → the time of day, or null.</summary>
    public static TimeSpan? ParseTime(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var m = Regex.Match(s.Trim(), @"^(\d{1,2})(?:[:h.](\d{2})?)?h?$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int min = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (h > 24 || min > 59 || h == 24 && min > 0) return null;
        return new TimeSpan(h, min, 0);
    }

    /// <summary>Is <paramref name="now"/> between the two times (from 22:00 to 08:00 goes over midnight). Unset = false.</summary>
    public static bool Between(TimeSpan now, string? from, string? to)
    {
        if (ParseTime(from) is not { } a || ParseTime(to) is not { } b || a == b) return false;
        return a < b ? now >= a && now < b : now >= a || now < b;
    }

    /// <summary>"07:30-09:30, 17:00-19:00": is <paramref name="now"/> in one of them. Empty = always.</summary>
    public static bool InAny(TimeSpan now, string? windows)
    {
        if (string.IsNullOrWhiteSpace(windows)) return true;
        bool any = false;
        foreach (var part in windows.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split(['-', '–'], 2, StringSplitOptions.TrimEntries);
            if (ends.Length != 2 || ParseTime(ends[0]) == null || ParseTime(ends[1]) == null) continue;
            any = true;
            if (Between(now, ends[0], ends[1])) return true;
        }
        return !any;   // nothing readable: don't silently switch it off
    }
}
