using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TicketServiceBot.Core.Tools;

public class TimetableToolbox(HttpClient http, TimeProvider time)
{
    private const int MaxJourneyLimit = 500; // Matches TimetableController.MaxLimit.
    private const string SelectionUnverified =
        "The selected journey could not be verified. Tell the traveller and suggest trying again.";
    private const string UnavailableNotice = "De gekozen reis is niet meer beschikbaar. Kies opnieuw uit de bijgewerkte vertrektijden.";
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Belgium = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    private static readonly JsonSerializerOptions JourneyJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly AsyncLocal<JourneyTurn?> _turn = new();

    internal async Task<(string Text, JourneyDetails[]? CardJourneys, TicketPurchase? Purchase, string? DeparturesCardReference)> RunJourneyTurnAsync(
        Func<Task<string>> run, bool cardRequested, bool textOnly, bool purchaseAllowed,
        TimetableSessionState state, TimeWindow? agreedWindow = null, string? request = null, string? timePrompt = null)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn(purchaseAllowed, agreedWindow)
        { TextOnly = textOnly, State = state, Request = request, TimePrompt = timePrompt };
        _turn.Value = turn;
        try
        {
            var text = await run();
            // A user-requested preview vetoes purchase; the model's asCard hint cannot replace a receipt.
            var preview = turn.SelectionAttempted || cardRequested;
            if (turn.PurchaseDenied)
                text = TicketPurchase.OptInPrompt;
            else if (turn.RejectedPurchasePrompt is { } rejected)
                text = rejected;
            else if (turn.InvalidPurchase && turn.Purchases.IsEmpty)
                text = "Er is geen ticket gekocht.";
            else if (preview && !turn.Purchases.IsEmpty)
                text = "Er is geen ticket gekocht.";
            else if (turn.Purchases.Count > 1)
                text = "Er is geen ticket gekocht. Voor welke reis wil je een dagticket kopen?";

            if (turn.SelectionAttempted)
            {
                if (turn.Selected is { } selected)
                    return (text, [selected], null, null);

                if (turn.UpdatedDepartures is { } updated)
                    return (string.IsNullOrWhiteSpace(text) ? UnavailableNotice : $"{UnavailableNotice}\n{text}",
                        updated, null, state.Remember(turn.UpdatedSearch!, updated));

                return (text, null, null, null);
            }

            var purchase = !preview && turn.Purchases.Count == 1 ? turn.Purchases.Keys.Single() : null;
            if (purchase is not null)
            {
                if (turn.HasFailedDepartureCheck(purchase))
                    return ("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.", null, null, null);
                if (agreedWindow is not null && !purchase.IsWithin(agreedWindow))
                    return (TimeWindow.InvalidTimePrompt, null, null, null);
                return (text, null, purchase, null);
            }

            if (textOnly)
                return (text, null, null, null);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if ((cardRequested || turn.AsCard) && turn.SearchCount == 1 &&
                turn.Searches.Values.Where(candidate => candidate.Journeys.Count > 0)
                    .Take(2).ToArray() is [var search])
            {
                if (ReadJourneys(search.Journeys) is not { } journeys)
                    return (text, null, null, null);

                return (text, journeys, null, journeys.Length > 1 ? state.Remember(search, journeys) : null);
            }

            return (text, null, null, null);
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
            if (turn.AgreedWindow is { } window && turn.TimePrompt is null)
                arriveBefore = window.ConstrainArrivalBefore(arriveAfter, arriveBefore);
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

        var inputKey = SearchKey(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore);
        // A service date keeps after-midnight trips, so a search for today stops before 24:00.
        if (!IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today)
            departBefore = "24:00";

        return await FetchJourneys(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore,
            limit, cancellationToken, inputKey);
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
        CancellationToken cancellationToken = default,
        string? inputKey = null)
    {
        var searchKey = SearchKey(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore);
        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}";
        var timeFilters = "";
        if (!string.IsNullOrWhiteSpace(departAfter)) timeFilters += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) timeFilters += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) timeFilters += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) timeFilters += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";

        var body = await Get($"{query}&limit={limit}{timeFilters}", cancellationToken);
        var turn = _turn.Value;
        if (turn is null || !body.TrimStart().StartsWith('{'))
            return body;

        try
        {
            if (ParseJourneyResponse(body) is { } result && result["journeys"] is JsonArray journeys)
            {
                var total = ReadTotal(result);
                if (journeys.Count == 0 && total != 0)
                    return body;

                var purchase = !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to) &&
                    DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    ? new TicketPurchase(from, to, day,
                        Clean(departAfter), Clean(departBefore), Clean(arriveAfter), Clean(arriveBefore)) : null;
                if (journeys.Count == 0)
                {
                    if (purchase is { HasTimeWindow: true })
                        turn.NoDepartures.TryAdd(purchase, 0);
                    purchase = null;
                }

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
                result["matchingDeparturesCardReferences"] = JsonSerializer.SerializeToNode(
                    turn.State.Cards.Where(card => card.Search.Key == searchKey || card.Search.InputKey == inputKey)
                        .Select(card => card.Reference));
                var summary = result.ToJsonString();
                turn.Searches[searchId] = new JourneySearch(searchKey, inputKey ?? searchKey, journeys, total, query, timeFilters, limit, purchase);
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
        var result = await FetchJourneys(from, to, Day(today), departAfter: now, departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        var todayEmpty = HasNoDepartures(result);
        if (!todayEmpty && !CoverageStartsOn(result, today.AddDays(1))) return result;

        var tomorrow = await FetchJourneys(from, to, Day(today.AddDays(1)), departAfter: "00:00", departBefore: "24:00",
            limit: 1, cancellationToken: cancellationToken);
        return todayEmpty ? tomorrow : $"{result}\n{tomorrow}";
    }

    public async Task<string> ShowJourney(string searchId, int number, bool fromEarlierCard = false,
        string? departuresCardReference = null, CancellationToken cancellationToken = default)
    {
        if (_turn.Value is not { } turn)
            return "A journey can only be shown during a chat turn.";

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) || number < 1)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        JourneyDetails? selected;
        if (fromEarlierCard || departuresCardReference is not null)
        {
            var cards = turn.State.Cards;
            var card = departuresCardReference is { } reference
                ? cards.FirstOrDefault(candidate => candidate.Reference == reference)
                : cards.Count == 1 ? cards[0] : null;
            if (departuresCardReference is not null && card is null)
                return "The earlier departures card has expired. Ask the traveller to rerun the search.";

            if (card is null)
                return "The earlier departures card could not be identified for this search; ask for clarification.";

            if (card.Search.Key != search.Key)
            {
                if (card.Search.InputKey != search.InputKey)
                    return "The earlier departures card could not be identified for this search; ask for clarification.";

                var body = await Get($"{card.Search.Query}&limit={search.Limit}{card.Search.TimeFilters}", cancellationToken);
                try
                {
                    if (ParseJourneyResponse(body) is not { } result || result["journeys"] is not JsonArray refreshed)
                        return SelectionUnverified;
                    search = card.Search with { Journeys = refreshed, Total = ReadTotal(result), Limit = search.Limit };
                }
                catch (JsonException)
                {
                    return SelectionUnverified;
                }
            }

            if (number > card.JourneyIdentities.Length)
                return "Ask the traveller to choose a valid journey number from the earlier departures card.";

            var original = card.JourneyIdentities[number - 1];
            var journeys = search.Journeys;
            var total = search.Total;
            selected = FindMatchingJourney(journeys, original);
            if (selected is null && total > journeys.Count)
            {
                var retryLimit = Math.Min(total.Value, MaxJourneyLimit);
                if (retryLimit > search.Limit)
                {
                    var body = await Get($"{search.Query}&limit={retryLimit}{search.TimeFilters}", cancellationToken);
                    try
                    {
                        if (ParseJourneyResponse(body) is not { } result || result["journeys"] is not JsonArray retried)
                            return SelectionUnverified;

                        journeys = retried;
                        total = ReadTotal(result);
                        selected = FindMatchingJourney(journeys, original);
                    }
                    catch (JsonException)
                    {
                        return SelectionUnverified;
                    }
                }
            }

            if (selected is null)
            {
                if (total != journeys.Count)
                    return SelectionUnverified;
                if (journeys.Count == 0)
                    return "That journey is no longer available, and no departures match this search.";
                if (ReadJourneys(journeys) is not { } updated)
                    return "This journey has no valid station details. Explain that the route cannot be displayed.";
                turn.UpdatedDepartures = updated;
                turn.UpdatedSearch = search;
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
        return turn.TextOnly
            ? "The bot will show the selected journey as plain text."
            : "The bot will show the selected journey as a card.";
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

    public string RequestTicketPurchase(string searchId, bool proposeIfNeeded = false)
    {
        if (_turn.Value is not { } turn)
            return "No matching journey search in this turn. No ticket was bought.";
        if (!turn.PurchaseAllowed && !proposeIfNeeded)
        {
            turn.PurchaseDenied = true;
            return TicketPurchase.OptInPrompt;
        }
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) ||
            search.Purchase is not { } purchase)
        {
            turn.InvalidPurchase = true;
            return "No matching journey search in this turn. No ticket was bought.";
        }
        var rejected = turn.TimePrompt;
        if (rejected is null && turn.Request is { } input && !purchase.MatchesRequest(input))
            rejected = turn.AgreedWindow is null ? purchase.ConfirmationPrompt : TimeWindow.InvalidTimePrompt;
        if (rejected is not null)
        {
            turn.RejectedPurchasePrompt ??= rejected;
            return rejected;
        }
        if (turn.Request is { } request && !proposeIfNeeded && !TicketPurchase.HasStatedRoute(request) &&
            !purchase.IsPurchaseCommand(request, requireExactItinerary: false))
        {
            turn.PurchaseDenied = true;
            return TicketPurchase.OptInPrompt;
        }

        turn.Purchases.TryAdd(purchase, 0);
        return "Purchase requested, not yet executed. Do not say that the ticket was bought.";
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

    private static JourneyDetails? FindMatchingJourney(JsonArray journeys, JourneyLegIdentity[] original)
    {
        foreach (var node in journeys)
        {
            if (ReadJourney(node) is { } candidate &&
                candidate.Legs.Select(JourneyLegIdentity.FromLeg).SequenceEqual(original))
                return candidate;
        }

        return null;
    }

    private static string SearchKey(
        string from,
        string to,
        string? date,
        string? departAfter,
        string? departBefore,
        string? arriveAfter,
        string? arriveBefore) =>
        string.Join('\u001f', from.ToUpperInvariant(), to.ToUpperInvariant(), DateKey(date), TimeKey(departAfter),
            TimeKey(departBefore), TimeKey(arriveAfter), TimeKey(arriveBefore));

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

    private sealed class JourneyTurn(bool purchaseAllowed, TimeWindow? agreedWindow)
    {
        public bool PurchaseAllowed { get; } = purchaseAllowed;
        public bool PurchaseDenied { get; set; }
        public bool InvalidPurchase { get; set; }
        public string? RejectedPurchasePrompt { get; set; }
        public TimeWindow? AgreedWindow { get; } = agreedWindow;
        public string? Request { get; init; }
        public string? TimePrompt { get; init; }
        public ConcurrentDictionary<string, JourneySearch> Searches { get; } = new();
        public required TimetableSessionState State { get; init; }
        public ConcurrentDictionary<TicketPurchase, byte> Purchases { get; } = new();
        public ConcurrentDictionary<TicketPurchase, byte> NoDepartures { get; } = new();
        public JourneyDetails? Selected { get; set; }
        public JourneyDetails[]? UpdatedDepartures { get; set; }
        public JourneySearch? UpdatedSearch { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool AsCard { get; set; }
        public bool TextOnly { get; init; }
        public int SearchCount;

        public bool HasFailedDepartureCheck(TicketPurchase purchase) =>
            NoDepartures.ContainsKey(purchase) ||
            (!purchase.HasTimeWindow && NoDepartures.Keys.Any(failed => failed.SameRouteAndDate(purchase))) ||
            NoDepartures.Keys.Any(failed => failed.SameRouteAndDate(purchase) &&
                (AgreedWindow is null ? !purchase.IsWithin(failed) :
                    !purchase.IsWithin(AgreedWindow) && failed.IsWithin(AgreedWindow)));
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

internal sealed class TimetableSessionState
{
    private const int MaxRememberedCards = 10;
    private readonly List<DeparturesCard> _cards = [];

    public IReadOnlyList<DeparturesCard> Cards => _cards;

    public string Remember(JourneySearch search, JourneyDetails[] journeys)
    {
        var reference = Guid.NewGuid().ToString("N");
        var identities = journeys.Select(journey => journey.Legs.Select(JourneyLegIdentity.FromLeg).ToArray()).ToArray();
        _cards.Add(new DeparturesCard(reference, search with { Journeys = new JsonArray(), Total = null }, identities));
        if (_cards.Count > MaxRememberedCards)
            _cards.RemoveAt(0);

        return reference;
    }
}

internal sealed record JourneySearch(string Key, string InputKey, JsonArray Journeys, int? Total, string Query, string TimeFilters, int Limit, TicketPurchase? Purchase);

internal sealed record DeparturesCard(string Reference, JourneySearch Search, JourneyLegIdentity[][] JourneyIdentities);

internal readonly record struct JourneyLegIdentity(
    string From, string To, string TrainNumber, bool IsBus,
    string GtfsTripId, DateOnly ServiceDate, int BoardingStopSequence, int AlightingStopSequence)
{
    public static JourneyLegIdentity FromLeg(JourneyLeg leg) =>
        new(leg.From, leg.To, leg.TrainNumber, leg.IsBus, leg.GtfsTripId, leg.ServiceDate,
            leg.BoardingStopSequence, leg.AlightingStopSequence);
}
