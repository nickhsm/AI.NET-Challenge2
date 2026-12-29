using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TicketServiceBot.Core.Tools;

public class TimetableToolbox(HttpClient http, TimeProvider time)
{
    private const int MaxJourneyLimit = 500; // Matches TimetableController.MaxLimit.
    private const string SelectionUnverified =
        "The returned timetable results are incomplete, so the selected journey could not be verified. Tell the traveller it could not be verified from the returned results instead of saying it is gone.";
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Belgium = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    private static readonly JsonSerializerOptions JourneyJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly AsyncLocal<JourneyTurn?> _turn = new();

    internal async Task<(string Text, JourneyDetails[]? CardJourneys,
        (string SearchId, JourneyQuery Query, int Total, bool SelectionUnconfirmed)? Departures, bool TextOnly)> RunJourneyTurnAsync(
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
                    return (text, [selected], null, textOnly);

                if (turn.UpdatedDepartures is { } updated)
                    return (text, updated.Journeys,
                        (updated.SearchId, updated.Query, updated.Journeys.Length, SelectionUnconfirmed: true), textOnly);

                if (turn.EmptyRefresh)
                    return (WithNotice("Ik kon de gekozen reis niet bevestigen omdat de bijgewerkte zoekopdracht geen passende vertrektijden opleverde.", text), null, null, textOnly);

                if (turn.SelectionUnverified)
                    return (WithNotice("Ik kon de gekozen reis niet verifiëren op basis van de bijgewerkte resultaten.", text), null, null, textOnly);

                return (text, null, null, textOnly);
            }

            if (textOnly)
                return (text, null, null, true);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if (turn.Searches.Count == 1)
            {
                var (searchId, search) = turn.Searches.Single();
                if (ReadJourneys(search.Journeys) is not { } journeys)
                    return (text, null, null, false);

                return (text, journeys,
                    journeys.Length > 1 ? (searchId, search.Query, search.Total, SelectionUnconfirmed: false) : null, false);
            }

            return (text, null, null, textOnly);
        }
        finally
        {
            _turn.Value = previous;
        }
    }

    private static string WithNotice(string notice, string text) =>
        string.IsNullOrWhiteSpace(text) ? notice : $"{notice}\n{text}";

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
        CancellationToken cancellationToken = default,
        string? departuresCardId = null)
    {
        var turn = _turn.Value;
        if (turn is not null && asCard == false)
            turn.PlainTextRequested = true;

        if (departuresCardId is not null)
        {
            if (turn is not null)
                turn.SelectionAttempted = true;
            if (turn?.State is not { Journeys: { } shown, Query: { } original } state || state.SearchId != departuresCardId)
                return "This departures card is no longer available; ask for the departure time.";

            var requested = new JourneyQuery(from, to, string.IsNullOrWhiteSpace(date) ? original.Date : date,
                departAfter, original.DefaultedDepartBefore && string.IsNullOrWhiteSpace(departBefore)
                    ? original.DepartBefore : departBefore, arriveAfter, arriveBefore);
            if (SearchKey(original) != SearchKey(requested))
                return "This search does not match the earlier departures card; ask for clarification.";

            return await FetchJourneys(original, Math.Max(limit, shown.Length), cancellationToken, departuresCardId);
        }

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
        var defaultedDepartBefore = !IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today;

        var query = new JourneyQuery(from, to, date, departAfter, defaultedDepartBefore ? "23:59:59" : departBefore,
            arriveAfter, arriveBefore, defaultedDepartBefore);
        return await FetchJourneys(query, limit, cancellationToken);
    }

    private async Task<string> FetchJourneys(
        JourneyQuery filters,
        int limit,
        CancellationToken cancellationToken,
        string? departuresCardId = null)
    {
        var body = await Get(JourneyUrl(filters, limit), cancellationToken);
        var turn = _turn.Value;
        if (turn is null || !body.TrimStart().StartsWith('{'))
            return body;

        try
        {
            if (ParseJourneyResponse(body) is { } result && result["journeys"] is JsonArray journeys)
            {
                var reportedTotal = ReadTotal(result);
                if (journeys.Count == 0 && (departuresCardId is null || reportedTotal != 0))
                    return body;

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
                            leg.Remove("boardingStopSequence");
                            leg.Remove("alightingStopSequence");
                        }
                }
                result["journeys"] = summaries;
                result["searchId"] = searchId;
                var summary = result.ToJsonString();
                turn.Searches[searchId] = new JourneySearch(filters, journeys, reportedTotal ?? journeys.Count,
                    limit, departuresCardId);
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
        var result = await FetchJourneys(new JourneyQuery(from, to, Day(today), now, "23:59:59"),
            limit: 1, cancellationToken: cancellationToken);
        var todayEmpty = HasNoDepartures(result);
        if (!todayEmpty && !CoverageStartsOn(result, today.AddDays(1))) return result;

        var tomorrow = await FetchJourneys(new JourneyQuery(from, to, Day(today.AddDays(1)), "00:00", "23:59:59"),
            limit: 1, cancellationToken: cancellationToken);
        return todayEmpty ? tomorrow : $"{result}\n{tomorrow}";
    }

    public async Task<string> ShowJourney(string searchId, int number, bool fromEarlierCard = false,
        CancellationToken cancellationToken = default)
    {
        if (_turn.Value is not { } turn)
            return "A journey can only be shown during a chat turn.";

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) || number < 1)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        JourneyDetails? selected;
        if (fromEarlierCard || search.DeparturesCardId is not null)
        {
            if (turn.State is not { Journeys: { } shown } state || state.SearchId != search.DeparturesCardId)
                return "This search does not identify the earlier departures card; ask for the departure time.";

            if (number > shown.Length)
                return "Ask the traveller to choose a valid journey number from the earlier departures card.";

            var original = shown[number - 1];
            var journeys = search.Journeys;
            int? total = search.Total;
            selected = FindMatchingJourney(journeys, original);
            var retryLimit = Math.Min(search.Total, MaxJourneyLimit);
            if (selected is null && search.Total > journeys.Count && retryLimit > search.Limit)
            {
                var body = await Get(JourneyUrl(search.Query, retryLimit), cancellationToken);
                try
                {
                    if (ParseJourneyResponse(body) is not { } result || result["journeys"] is not JsonArray retried)
                        return Unverified();

                    journeys = retried;
                    total = ReadTotal(result);
                    selected = FindMatchingJourney(journeys, original);
                }
                catch (JsonException)
                {
                    return Unverified();
                }
            }

            if (selected is null)
            {
                if (total != journeys.Count)
                    return Unverified();
                if (journeys.Count == 0)
                {
                    turn.EmptyRefresh = true;
                    return "No departures match this refreshed search. Tell the traveller that the selected journey could not be confirmed.";
                }
                if (ReadJourneys(journeys) is not { } updated)
                    return "This journey has no valid station details. Explain that the route cannot be displayed.";
                if (original.Legs.Any(MissingTripIdentity) ||
                    updated.Any(journey => journey.Legs.Any(MissingTripIdentity)))
                    return Unverified();
                turn.UpdatedDepartures = (searchId, search.Query, updated);
                return "The selected journey could not be confirmed from the refreshed results. The bot will explain this, show the updated departures, and ask the traveller to choose again. Do not make a claim about whether the selected journey still runs.";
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

        string Unverified()
        {
            turn.SelectionUnverified = true;
            return SelectionUnverified;
        }
    }

    private static string JourneyUrl(JourneyQuery filters, int limit)
    {
        var (from, to, date, departAfter, departBefore, arriveAfter, arriveBefore, _) = filters;
        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(departAfter)) query += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) query += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) query += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) query += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";
        return query;
    }

    private static JsonObject? ParseJourneyResponse(string body) =>
        JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;

    private static int? ReadTotal(JsonObject result) =>
        result["total"] is JsonValue value && value.TryGetValue<int>(out var total) ? total : null;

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
                first.GtfsTripId != second.GtfsTripId || first.ServiceDate != second.ServiceDate ||
                first.BoardingStopSequence != second.BoardingStopSequence ||
                first.AlightingStopSequence != second.AlightingStopSequence)
                return false;
        }

        return true;
    }

    private static bool MissingTripIdentity(JourneyLeg leg) =>
        string.IsNullOrWhiteSpace(leg.GtfsTripId) || leg.ServiceDate is null ||
        leg.BoardingStopSequence is null || leg.AlightingStopSequence is null;

    private static string SearchKey(JourneyQuery query) =>
        string.Join('\u001f', query.From.ToUpperInvariant(), query.To.ToUpperInvariant(), DateKey(query.Date),
            TimeKey(query.DepartAfter), TimeKey(query.DepartBefore), TimeKey(query.ArriveAfter), TimeKey(query.ArriveBefore));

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

    private sealed record JourneySearch(JourneyQuery Query, JsonArray Journeys, int Total, int Limit, string? DeparturesCardId);

    private sealed class JourneyTurn
    {
        public ConcurrentDictionary<string, JourneySearch> Searches { get; } = new();
        public TimetableSessionState? State { get; init; }
        public JourneyDetails? Selected { get; set; }
        public (string SearchId, JourneyQuery Query, JourneyDetails[] Journeys)? UpdatedDepartures { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool EmptyRefresh { get; set; }
        public bool SelectionUnverified { get; set; }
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

internal sealed record JourneyQuery(string From, string To, string Date, string? DepartAfter = null,
    string? DepartBefore = null, string? ArriveAfter = null, string? ArriveBefore = null, bool DefaultedDepartBefore = false);

internal sealed class TimetableSessionState
{
    // shortcut: retain only the latest departures card; ask for a departure time for older cards.
    public string? SearchId { get; set; }
    public JourneyQuery? Query { get; set; }
    public JourneyDetails[]? Journeys { get; set; }
}
