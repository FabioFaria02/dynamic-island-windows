using System.Net.Http;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>
/// Real-time arrivals at an STCP stop (Porto buses), from the same public API horariostcp.pt uses:
/// https://stcp.pt/api/stops/{code}/realtime. Not affiliated with STCP; it can change without notice.
/// </summary>
public static class StcpService
{
    /// <param name="At">When it is expected, by the API's own estimate (counts down by itself); null when not given.</param>
    public sealed record Arrival(string Line, string Headsign, double Minutes, bool Delayed, string TripId, string? Color, DateTimeOffset? At = null);
    public sealed record Stop(string Code, string Name, List<Arrival> Arrivals);

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Atoll");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    public static async Task<Stop?> FetchAsync(string code, CancellationToken ct = default)
    {
        code = code.Trim().ToUpperInvariant();
        if (code.Length == 0 || code.Length > 12 || !code.All(char.IsAsciiLetterOrDigit)) return null;
        var json = await Http.GetStringAsync($"https://stcp.pt/api/stops/{Uri.EscapeDataString(code)}/realtime", ct);
        return Parse(code, json);
    }

    /// <summary>The API's answer, soonest first; null when the stop is unknown.</summary>
    internal static Stop? Parse(string code, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _)) return null;
        string name = root.TryGetProperty("stop_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? code : code;
        var list = new List<Arrival>();
        if (root.TryGetProperty("arrivals", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
            {
                string Str(string key) => a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (!a.TryGetProperty("arrival_minutes", out var m) || !m.TryGetDouble(out double mins)) continue;
                var line = Str("route_short_name");
                if (line.Length == 0) continue;
                DateTimeOffset? at = DateTimeOffset.TryParse(Str("estimated_arrival_time"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
                list.Add(new Arrival(line, Capitalize(Str("trip_headsign")), mins, Str("status") == "DELAYED",
                    Str("trip_id") is { Length: > 0 } id ? id : line + "|" + Str("estimated_arrival_time"), Str("route_color") is { Length: > 0 } c ? c : null, at));
            }
        list.Sort((x, y) => x.Minutes.CompareTo(y.Minutes));
        return new Stop(code, Capitalize(name), list);
    }

    /// <summary>"702, 701" → those lines only; empty = all.</summary>
    public static IEnumerable<Arrival> OnLines(IEnumerable<Arrival> arrivals, string? lines)
    {
        var want = (lines ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return want.Length == 0 ? arrivals : arrivals.Where(a => want.Contains(a.Line, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>"CONDE FERREIRA" → "Conde Ferreira" (names come in capitals).</summary>
    internal static string Capitalize(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Any(char.IsLower)) return s;
        var lower = new[] { "de", "da", "do", "das", "dos", "e" };
        return string.Join(' ', s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select((w, i) => i > 0 && lower.Contains(w) ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }
}
