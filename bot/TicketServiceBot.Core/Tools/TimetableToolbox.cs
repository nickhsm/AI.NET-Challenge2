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

    internal async Task<(string Text, JourneyDetails[]? CardJourneys, TicketPurchase? Purchase)> RunJourneyTurnAsync(
        Func<Task<string>> run, bool cardRequested, bool textOnly, bool purchaseAllowed, TimeWindow? agreedWindow = null)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn(purchaseAllowed, agreedWindow) { TextOnly = textOnly };
        _turn.Value = turn;
        try
        {
            var text = await run();
            // A user-requested preview vetoes purchase; the model's asCard hint cannot replace a receipt.
            var preview = turn.SelectionAttempted || cardRequested;
            if (turn.PurchaseDenied)
                text = TicketPurchase.OptInPrompt;
            else if (preview && !turn.Purchases.IsEmpty)
                text = "Er is geen ticket gekocht.";

            if (turn.SelectionAttempted)
                return (text, turn.Selected is { } selected ? [selected] : null, null);

            var purchase = !preview && turn.Purchases.Count == 1 ? turn.Purchases.Keys.Single() : null;
            if (purchase is not null)
                return turn.HasFailedDepartureCheck(purchase)
                    ? ("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.", null, null)
                    : (text, null, purchase);

            if (textOnly)
                return (text, null, null);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if ((cardRequested || turn.AsCard) && turn.SearchCount == 1 &&
                turn.Searches.Values.SingleOrDefault().Journeys is { } results)
            {
                var journeys = new JourneyDetails[results.Count];
                for (var index = 0; index < results.Count; index++)
                {
                    if (ReadJourney(results[index]) is not { } journey)
                        return (text, null, null);
                    journeys[index] = journey;
                }
                return (text, journeys, null);
            }

            return (text, null, null);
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
        bool asCard = false,
        CancellationToken cancellationToken = default)
    {
        var turn = _turn.Value;
        if (turn is not null)
        {
            Interlocked.Increment(ref turn.SearchCount);
            if (asCard)
                turn.AsCard = true;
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

        // A service date keeps after-midnight trips, so a search for today stops before 24:00.
        if (!IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today)
            departBefore = "24:00";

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
                    is JsonObject result && result["journeys"] is JsonArray journeys)
            {
                var purchase = !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to) &&
                    DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    ? new TicketPurchase(from, to, day,
                        Clean(departAfter), Clean(departBefore), Clean(arriveAfter), Clean(arriveBefore)) : null;
                if (journeys.Count > 0)
                {
                    var searchId = Guid.NewGuid().ToString("N");
                    var summaries = (JsonArray)journeys.DeepClone();
                    foreach (var journey in summaries.OfType<JsonObject>())
                    {
                        if (journey["legs"] is JsonArray legs)
                            foreach (var leg in legs.OfType<JsonObject>())
                                leg.Remove("stationNames");
                    }
                    result["journeys"] = summaries;
                    result["searchId"] = searchId;
                    var summary = result.ToJsonString();
                    turn.Searches[searchId] = (journeys, purchase);
                    return summary;
                }
                if (purchase is { HasTimeWindow: true })
                    turn.NoDepartures.TryAdd(purchase, 0);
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
        var result = await FetchJourneys(from, to, Day(today), departAfter: now, departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        var todayEmpty = HasNoDepartures(result);
        if (!todayEmpty && !CoverageStartsOn(result, today.AddDays(1))) return result;

        var tomorrow = await FetchJourneys(from, to, Day(today.AddDays(1)), departAfter: "00:00", departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        return todayEmpty ? tomorrow : $"{result}\n{tomorrow}";
    }

    public string ShowJourney(string searchId, int number)
    {
        if (_turn.Value is not { } turn)
            return "A journey can only be shown during a chat turn.";

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) ||
            number < 1 || number > search.Journeys.Count)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        var selected = ReadJourney(search.Journeys[number - 1]);
        if (selected is null)
            return "This journey has no valid station details. Explain that the route cannot be displayed.";

        turn.Selected = selected;
        return turn.TextOnly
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

    public string RequestTicketPurchase(string searchId)
    {
        if (_turn.Value is not { } turn)
            return "No matching journey search in this turn. No ticket was bought.";
        if (!turn.PurchaseAllowed)
        {
            turn.PurchaseDenied = true;
            return TicketPurchase.OptInPrompt;
        }
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) ||
            search.Purchase is not { } purchase)
            return "No matching journey search in this turn. No ticket was bought.";

        turn.Purchases.TryAdd(purchase, 0);
        return "Purchase requested, not yet executed. Do not say that the ticket was bought.";
    }

    private sealed class JourneyTurn(bool purchaseAllowed, TimeWindow? agreedWindow)
    {
        public bool PurchaseAllowed { get; } = purchaseAllowed;
        public bool PurchaseDenied { get; set; }
        public ConcurrentDictionary<string, (JsonArray Journeys, TicketPurchase? Purchase)> Searches { get; } = new();
        public ConcurrentDictionary<TicketPurchase, byte> Purchases { get; } = new();
        public ConcurrentDictionary<TicketPurchase, byte> NoDepartures { get; } = new();
        public JourneyDetails? Selected { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool AsCard { get; set; }
        public bool TextOnly { get; init; }
        public int SearchCount;

        public bool HasFailedDepartureCheck(TicketPurchase purchase) =>
            NoDepartures.ContainsKey(purchase) ||
            (!purchase.HasTimeWindow && NoDepartures.Keys.Any(failed => failed.SameRouteAndDate(purchase))) ||
            (agreedWindow is not null
                ? !purchase.IsWithin(agreedWindow)
                : NoDepartures.Keys.Any(failed => failed.SameRouteAndDate(purchase) && !purchase.IsWithin(failed)));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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
