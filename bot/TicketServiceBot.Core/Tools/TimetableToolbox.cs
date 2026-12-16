using System.Globalization;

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

        return $"{Day(today)} ({today.ToString("dddd", Dutch)}), het is nu {now:HH:mm}. " +
               $"Volgende maandag: {Day(nextMonday)}. " +
               $"Morgen: {Day(today.AddDays(1))}. Overmorgen: {Day(today.AddDays(2))}.";
    }

    public Task<string> SearchStations(string query, CancellationToken cancellationToken = default) =>
        Get($"api/stations?query={Uri.EscapeDataString(query)}", cancellationToken);

    public Task<string> FindJourneys(
        string from,
        string to,
        string date,
        string? departAfter = null,
        string? departBefore = null,
        string? arriveAfter = null,
        string? arriveBefore = null,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(departAfter)) query += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) query += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) query += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) query += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";

        return Get(query, cancellationToken);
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
