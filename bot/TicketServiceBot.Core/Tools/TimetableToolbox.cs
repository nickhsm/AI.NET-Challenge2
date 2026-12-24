using System.Globalization;
using System.Text.Json;

namespace TicketServiceBot.Core.Tools;

public class TimetableToolbox(HttpClient http, TimeProvider time)
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Belgium = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    // Includes the time and the next Monday, so the model never has to add days or hours itself.
    public string CurrentDateTime()
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Belgium);
        var today = DateOnly.FromDateTime(now.DateTime);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var nextMonday = today.AddDays(daysUntilMonday == 0 ? 7 : daysUntilMonday);

        return $"{Day(today)} ({today.ToString("dddd", Dutch)}), het is nu {now:HH:mm:ss}. " +
               $"Volgende maandag: {Day(nextMonday)}. " +
               $"Morgen: {Day(today.AddDays(1))}. Overmorgen: {Day(today.AddDays(2))}.";
    }

    public Task<string> SearchStations(string query, CancellationToken cancellationToken = default) =>
        Get($"api/stations?query={Uri.EscapeDataString(query)}", cancellationToken);

    public Task<string> FindJourneys(
        string from,
        string to,
        string? date = null,
        string? departAfter = null,
        string? departBefore = null,
        string? arriveAfter = null,
        string? arriveBefore = null,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Belgium);
        var today = DateOnly.FromDateTime(now.DateTime);
        if (string.IsNullOrWhiteSpace(date))
        {
            if (string.IsNullOrWhiteSpace(departAfter) && string.IsNullOrWhiteSpace(departBefore) &&
                string.IsNullOrWhiteSpace(arriveAfter) && string.IsNullOrWhiteSpace(arriveBefore))
                return FindNextJourney(from, to, today, now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), cancellationToken);

            date = Day(today);
        }

        // A service date keeps after-midnight trips, so a search for today stops before 24:00.
        if (!IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today)
            departBefore = "24:00";

        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(departAfter)) query += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) query += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) query += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) query += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";

        return Get(query, cancellationToken);
    }

    private async Task<string> FindNextJourney(string from, string to, DateOnly today, string now, CancellationToken cancellationToken)
    {
        // GTFS can put tomorrow's departures on today's service date; compare one calendar day at a time.
        var result = await FindJourneys(from, to, Day(today), departAfter: now, departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        var todayEmpty = HasNoDepartures(result);
        if (!todayEmpty && !CoverageStartsOn(result, today.AddDays(1))) return result;

        var tomorrow = await FindJourneys(from, to, Day(today.AddDays(1)), departAfter: "00:00", departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        return todayEmpty ? tomorrow : $"{result}\n{tomorrow}";
    }

    private static bool CoverageStartsOn(string result, DateOnly date)
    {
        const string prefix = "HTTP 422: ";
        if (!result.StartsWith(prefix, StringComparison.Ordinal)) return false;

        try
        {
            using var json = JsonDocument.Parse(result[prefix.Length..]);
            var root = json.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("title", out var title) &&
                title.ValueKind == JsonValueKind.String && title.GetString() == "outside-coverage" &&
                root.TryGetProperty("firstDate", out var firstDate) &&
                firstDate.ValueKind == JsonValueKind.String &&
                DateOnly.TryParseExact(firstDate.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) &&
                day == date;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool HasNoDepartures(string result)
    {
        try
        {
            using var json = JsonDocument.Parse(result);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("journeys", out var journeys) &&
                journeys.ValueKind == JsonValueKind.Array && journeys.GetArrayLength() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsAfterMidnight(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return false;
        var parts = time.Split(':');
        return parts.Length is 2 or 3 &&
            int.TryParse(parts[0], out var hours) &&
            hours >= 24;
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<string> Get(string uri, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(uri, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return response.IsSuccessStatusCode ? body : $"HTTP {(int)response.StatusCode}: {body}";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return "The timetable service is unreachable. Tell the user to try again later.";
        }
    }
}
