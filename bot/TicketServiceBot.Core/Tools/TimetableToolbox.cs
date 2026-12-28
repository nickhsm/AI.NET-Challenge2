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

    internal async Task<(string Text, JourneyDetails[]? CardJourneys, bool ShowDepartures, bool TextOnly)> RunJourneyTurnAsync(
        bool plainTextRequested, TimetableSessionState state, Func<Task<string>> run)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn { TextOnly = plainTextRequested, State = state };
        _turn.Value = turn;
        try
        {
            var text = await run();
            var textOnly = turn.TextOnly || turn.PlainTextRequested;
            if (turn.SelectionAttempted)
            {
                if (turn.Selected is { } selected)
                {
                    Clear(state);
                    return (text, [selected], false, textOnly);
                }

                if (turn.UpdatedDepartures is { } updated)
                {
                    Remember(state, turn.UpdatedSearchKey!, updated);
                    return (text, updated, true, textOnly);
                }

                return (text, null, false, textOnly);
            }

            if (textOnly)
                return (text, null, false, true);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if (turn.Searches.Count == 1 &&
                turn.Searches.Values.Single() is { } search)
            {
                if (ReadJourneys(search.Journeys) is not { } journeys)
                    return (text, null, false, false);

                if (journeys.Length > 1)
                    Remember(state, search.Key, journeys);
                else
                    Clear(state);

                return (text, journeys, false, false);
            }

            return (text, null, false, textOnly);
        }
        finally
        {
            _turn.Value = previous;
        }
    }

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

    public async Task<string> FindJourneys(
        string from,
        string to,
        string? date = null,
        string? departAfter = null,
        string? departBefore = null,
        string? arriveAfter = null,
        string? arriveBefore = null,
        int limit = 10,
        bool? asCard = null,
        CancellationToken cancellationToken = default)
    {
        var turn = _turn.Value;
        if (turn is not null && asCard == false)
            turn.PlainTextRequested = true;

        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Belgium);
        var today = DateOnly.FromDateTime(now.DateTime);
        if (string.IsNullOrWhiteSpace(date))
        {
            if (string.IsNullOrWhiteSpace(departAfter) && string.IsNullOrWhiteSpace(departBefore) &&
                string.IsNullOrWhiteSpace(arriveAfter) && string.IsNullOrWhiteSpace(arriveBefore))
                return await FindNextJourney(from, to, today, now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), cancellationToken);

            date = Day(today);
        }

        // A service date keeps after-midnight trips, so a search for today stops at 23:59:59.
        if (!IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today)
            departBefore = "23:59:59";

        if (_turn.Value?.State is { Journeys: { } shown } state &&
            state.SearchKey == SearchKey(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore))
            limit = Math.Max(limit, shown.Length);

        return await FetchJourneys(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore,
            limit, cancellationToken);
    }

    private async Task<string> FetchJourneys(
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
        var searchKey = SearchKey(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore);
        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(departAfter)) query += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) query += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) query += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) query += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";

        var body = await Get(query, cancellationToken);
        var turn = _turn.Value;
        if (turn is null || !body.TrimStart().StartsWith('{'))
            return body;

        try
        {
            if (JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })
                    is JsonObject result && result["journeys"] is JsonArray { Count: > 0 } journeys)
            {
                var total = result["total"] is JsonValue value && value.TryGetValue<int>(out var count)
                    ? count : journeys.Count;
                var searchId = Guid.NewGuid().ToString("N");
                var summaries = (JsonArray)journeys.DeepClone();
                foreach (var journey in summaries.OfType<JsonObject>())
                {
                    journey.Remove("departurePhoto");
                    journey.Remove("arrivalPhoto");
                    if (journey["legs"] is JsonArray legs)
                        foreach (var leg in legs.OfType<JsonObject>())
                        {
                            leg.Remove("stationNames");
                            leg.Remove("intermediateArrivalTimes");
                            leg.Remove("gtfsTripId");
                            leg.Remove("serviceDate");
                        }
                }
                result["journeys"] = summaries;
                result["searchId"] = searchId;
                var summary = result.ToJsonString();
                turn.Searches[searchId] = new JourneySearch(searchKey, journeys, total);
                return summary;
            }
        }
        catch (JsonException)
        {
            return "The timetable returned invalid journey data.";
        }

        return body;
    }

    private async Task<string> FindNextJourney(string from, string to, DateOnly today, string now, CancellationToken cancellationToken)
    {
        // GTFS can put tomorrow's departures on today's service date; compare one calendar day at a time.
        var result = await FetchJourneys(from, to, Day(today), departAfter: now, departBefore: "23:59:59",
            limit: 1, cancellationToken: cancellationToken);
        var todayEmpty = HasNoDepartures(result);
        if (!todayEmpty && !CoverageStartsOn(result, today.AddDays(1))) return result;

        var tomorrow = await FetchJourneys(from, to, Day(today.AddDays(1)), departAfter: "00:00", departBefore: "23:59:59",
            limit: 1, cancellationToken: cancellationToken);
        return todayEmpty ? tomorrow : $"{result}\n{tomorrow}";
    }

    public string ShowJourney(string searchId, int number)
    {
        if (_turn.Value is not { } turn)
            return "A journey can only be shown during a chat turn.";

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) || number < 1)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        JourneyDetails? selected;
        if (turn.State is { Journeys: { } shown } && turn.State.SearchKey == search.Key)
        {
            if (number > shown.Length)
                return "Choose a valid journey number from a findJourneys result in this turn.";

            var original = shown[number - 1];
            selected = FindMatchingJourney(search.Journeys, original);
            if (selected is null)
            {
                if (ReadJourneys(search.Journeys) is not { } updated)
                    return "This journey has no valid station details. Explain that the route cannot be displayed.";
                if (search.Journeys.Count < search.Total || original.Legs.Any(MissingTripIdentity) ||
                    updated.Any(journey => journey.Legs.Any(MissingTripIdentity)))
                    return "The returned timetable results are incomplete, so the selected journey could not be verified. Tell the traveller it could not be verified from the returned results instead of saying it is gone.";
                turn.UpdatedDepartures = updated;
                turn.UpdatedSearchKey = search.Key;
                return "That journey is no longer available. The bot will show the updated departures; ask the traveller to choose again.";
            }
        }
        else
        {
            if (number > search.Journeys.Count)
                return "Choose a valid journey number from a findJourneys result in this turn.";
            selected = ReadJourney(search.Journeys[number - 1]);
        }

        if (selected is null)
            return "This journey has no valid station details. Explain that the route cannot be displayed.";

        turn.Selected = selected;
        return turn.TextOnly || turn.PlainTextRequested
            ? "The bot will show the selected journey as plain text."
            : "The bot will show the selected journey as a card.";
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

    private static JourneyDetails? ReadJourney(JsonNode? node)
    {
        try
        {
            var journey = node.Deserialize<JourneyDetails>(JourneyJson);
            if (journey is { Legs.Length: > 0 } && journey.Legs.All(leg => leg is { StationNames.Length: >= 2 } &&
                    !leg.StationNames.Any(string.IsNullOrWhiteSpace) &&
                    leg.StationNames[0] == leg.From && leg.StationNames[^1] == leg.To))
                return journey;
        }
        catch (JsonException)
        {
            // Old or malformed timetable responses cannot supply an authoritative card.
        }

        return null;
    }

    private static JourneyDetails[]? ReadJourneys(JsonArray journeys)
    {
        var result = new JourneyDetails[journeys.Count];
        for (var index = 0; index < journeys.Count; index++)
        {
            if (ReadJourney(journeys[index]) is not { } journey)
                return null;
            result[index] = journey;
        }

        return result;
    }

    private static JourneyDetails? FindMatchingJourney(JsonArray journeys, JourneyDetails original)
    {
        foreach (var node in journeys)
        {
            if (ReadJourney(node) is { } candidate && SameJourney(candidate, original))
                return candidate;
        }

        return null;
    }

    private static bool SameJourney(JourneyDetails left, JourneyDetails right)
    {
        if (left.Legs.Length != right.Legs.Length)
            return false;

        for (var index = 0; index < left.Legs.Length; index++)
        {
            var first = left.Legs[index];
            var second = right.Legs[index];
            if (first.From != second.From || first.To != second.To ||
                MissingTripIdentity(first) ||
                first.GtfsTripId != second.GtfsTripId || first.ServiceDate != second.ServiceDate)
                return false;
        }

        return true;
    }

    private static bool MissingTripIdentity(JourneyLeg leg) =>
        string.IsNullOrWhiteSpace(leg.GtfsTripId) || leg.ServiceDate is null;

    private static string SearchKey(
        string from,
        string to,
        string? date,
        string? departAfter,
        string? departBefore,
        string? arriveAfter,
        string? arriveBefore) =>
        string.Join('\u001f', from.ToUpperInvariant(), to.ToUpperInvariant(), DateKey(date),
            TimeKey(departAfter), TimeKey(departBefore), TimeKey(arriveAfter), TimeKey(arriveBefore));

    private static string DateKey(string? date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? Day(day)
            : date ?? "";

    // Mirrors TimetableController.TryParseTime so equivalent bounds share a key while different bounds stay distinct.
    private static string TimeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        var parts = value.Split(':');
        if (parts.Length is 2 or 3 &&
            int.TryParse(parts[0], out var hours) &&
            int.TryParse(parts[1], out var minutes) &&
            hours is >= 0 and <= 46 &&
            minutes is >= 0 and <= 59)
        {
            var seconds = 0;
            if (parts.Length == 2 || (int.TryParse(parts[2], out seconds) && seconds is >= 0 and <= 59))
                return new TimeSpan(hours, minutes, seconds).ToString();
        }

        return value.Trim();
    }

    private static void Remember(TimetableSessionState state, string searchKey, JourneyDetails[] journeys)
    {
        state.SearchKey = searchKey;
        state.Journeys = journeys;
    }

    private static void Clear(TimetableSessionState state)
    {
        state.SearchKey = null;
        state.Journeys = null;
    }

    private sealed record JourneySearch(string Key, JsonArray Journeys, int Total);

    private sealed class JourneyTurn
    {
        public ConcurrentDictionary<string, JourneySearch> Searches { get; } = new();
        public TimetableSessionState? State { get; init; }
        public JourneyDetails? Selected { get; set; }
        public JourneyDetails[]? UpdatedDepartures { get; set; }
        public string? UpdatedSearchKey { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool PlainTextRequested { get; set; }
        public bool TextOnly { get; init; }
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

internal sealed class TimetableSessionState
{
    public string? SearchKey { get; set; }
    public JourneyDetails[]? Journeys { get; set; }
}
