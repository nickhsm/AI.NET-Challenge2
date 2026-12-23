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
        Func<Task<string>> run, bool cardRequested, bool textOnly, bool purchaseAllowed)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn(purchaseAllowed);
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
                return (text, textOnly || turn.Selected is not { } selected ? null : [selected], null);

            TicketPurchase? purchase = null;
            long purchaseOrder = 0;
            if (!preview && turn.Purchases.Count == 1)
                (purchase, purchaseOrder) = turn.Purchases.Single();

            if (purchase is not null)
                return turn.HasFailedDepartureCheck(purchase, purchaseOrder)
                    ? ("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.", null, null)
                    : (text, null, purchase);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if (!textOnly && (cardRequested || turn.AsCard) && turn.SearchCount == 1 &&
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

        var query = $"api/journeys?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&date={Uri.EscapeDataString(date)}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(departAfter)) query += $"&departAfter={Uri.EscapeDataString(departAfter)}";
        if (!string.IsNullOrWhiteSpace(departBefore)) query += $"&departBefore={Uri.EscapeDataString(departBefore)}";
        if (!string.IsNullOrWhiteSpace(arriveAfter)) query += $"&arriveAfter={Uri.EscapeDataString(arriveAfter)}";
        if (!string.IsNullOrWhiteSpace(arriveBefore)) query += $"&arriveBefore={Uri.EscapeDataString(arriveBefore)}";

        var body = await Get(query, cancellationToken);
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
                var order = turn.NextSearchOrder();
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
                    turn.Searches[searchId] = (journeys, purchase, order);
                    return summary;
                }
                if (purchase is { HasTimeWindow: true })
                    turn.NoDepartures.TryAdd(purchase, order);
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

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) ||
            number < 1 || number > search.Journeys.Count)
            return "Choose a valid journey number from a findJourneys result in this turn.";

        var selected = ReadJourney(search.Journeys[number - 1]);
        if (selected is null)
            return "This journey has no valid station details. Explain that the route cannot be displayed.";

        turn.Selected = selected;
        return "The bot will show the selected journey as a card.";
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

        turn.Purchases.TryAdd(purchase, search.Order);
        return "Purchase requested, not yet executed. Do not say that the ticket was bought.";
    }

    private sealed class JourneyTurn(bool purchaseAllowed)
    {
        private long _searchOrder;

        public bool PurchaseAllowed { get; } = purchaseAllowed;
        public bool PurchaseDenied { get; set; }
        public ConcurrentDictionary<string, (JsonArray Journeys, TicketPurchase? Purchase, long Order)> Searches { get; } = new();
        public ConcurrentDictionary<TicketPurchase, long> Purchases { get; } = new();
        public ConcurrentDictionary<TicketPurchase, long> NoDepartures { get; } = new();
        public JourneyDetails? Selected { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool AsCard { get; set; }
        public int SearchCount;

        public long NextSearchOrder() => Interlocked.Increment(ref _searchOrder);

        public bool HasFailedDepartureCheck(TicketPurchase purchase, long purchaseOrder) =>
            NoDepartures.ContainsKey(purchase) ||
            (!purchase.HasTimeWindow && NoDepartures.Keys.Any(failed => failed.SameRouteAndDate(purchase))) ||
            NoDepartures.Any(failed => failed.Value < purchaseOrder &&
                failed.Key.SameRouteAndDate(purchase) && !purchase.IsWithin(failed.Key));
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
