using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TicketServiceBot.Core.Tools;

public class TimetableToolbox(HttpClient http, TimeProvider time)
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Belgium = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    private static readonly JsonSerializerOptions JourneyJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly AsyncLocal<JourneyTurn?> _turn = new();

    internal async Task<(string Text, JourneyDetails? Journey)> RunJourneyTurnAsync(Func<Task<string>> run)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn();
        _turn.Value = turn;
        try
        {
            var text = await run();
            return (text, turn.Selected);
        }
        finally
        {
            _turn.Value = previous;
        }
    }

    // Includes the next Monday and the next two days so the model never has to add days itself.
    public string CurrentDate()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(time.GetUtcNow().UtcDateTime, Belgium));
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var nextMonday = today.AddDays(daysUntilMonday == 0 ? 7 : daysUntilMonday);

        return $"{Day(today)} ({today.ToString("dddd", Dutch)}). " +
               $"Volgende maandag: {Day(nextMonday)}. " +
               $"Morgen: {Day(today.AddDays(1))}. Overmorgen: {Day(today.AddDays(2))}.";
    }

    public Task<string> SearchStations(string query, CancellationToken cancellationToken = default) =>
        Get($"api/stations?query={Uri.EscapeDataString(query)}", cancellationToken);

    public async Task<string> FindJourneys(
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

        var body = await Get(query, cancellationToken);
        if (_turn.Value is not { } turn || !body.TrimStart().StartsWith('{'))
            return body;

        try
        {
            if (JsonNode.Parse(body) is JsonObject result && result["journeys"] is JsonArray { Count: > 0 } journeys)
            {
                var searchId = Guid.NewGuid().ToString("N");
                turn.Searches[searchId] = journeys;
                var summaries = (JsonArray)journeys.DeepClone();
                foreach (var journey in summaries.OfType<JsonObject>())
                {
                    if (journey["legs"] is JsonArray legs)
                        foreach (var leg in legs.OfType<JsonObject>())
                            leg.Remove("stops");
                }
                result["journeys"] = summaries;
                result["searchId"] = searchId;
                return result.ToJsonString();
            }
        }
        catch (JsonException)
        {
            return "The timetable returned invalid journey data.";
        }

        return body;
    }

    public string ShowJourney(string searchId, int number)
    {
        if (_turn.Value is not { } turn)
            return "A journey can only be shown during a chat turn.";

        turn.Selected = null;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var journeys) ||
            number < 1 || number > journeys.Count)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        try
        {
            var journey = journeys[number - 1].Deserialize<JourneyDetails>(JourneyJson);
            if (journey is { Legs.Length: > 0 } && journey.Legs.All(leg => leg is { Stops.Length: >= 2 } &&
                    !leg.Stops.Any(string.IsNullOrWhiteSpace) && leg.Stops[0] == leg.From && leg.Stops[^1] == leg.To))
            {
                turn.Selected = journey;
                return "The bot will show the selected journey as a card.";
            }
        }
        catch (JsonException)
        {
            // Old or malformed timetable responses cannot supply an authoritative card.
        }

        return "This journey has no valid station details. Explain that the route cannot be displayed.";
    }

    private sealed class JourneyTurn
    {
        public ConcurrentDictionary<string, JsonArray> Searches { get; } = new();
        public JourneyDetails? Selected { get; set; }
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
