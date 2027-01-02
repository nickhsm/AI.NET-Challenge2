using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TicketServiceBot.Core.Conversation;
using TicketServiceBot.Core.Models;

namespace TicketServiceBot.Core.Tools;

public class TimetableToolbox(HttpClient http, TimeProvider time)
{
    private const int MaxJourneyLimit = 500; // Matches TimetableController.MaxLimit.
    private const string SelectionUnverified =
        "De gekozen reis kon niet worden geverifieerd. Meld dit aan de reiziger en stel voor om het opnieuw te proberen.";
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Belgium = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    private static readonly JsonSerializerOptions JourneyJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly AsyncLocal<JourneyTurn?> _turn = new();

    internal async Task<TimetableReply> RunTimetableTurnAsync(
        Func<Task<string>> run,
        bool cardRequested,
        bool textOnly,
        bool purchaseAllowed,
        TimetableSessionState state,
        TimeWindow? agreedWindow = null,
        string? request = null,
        string? timePrompt = null,
        (TicketPurchase Ticket, PurchaseReply Kind)? revision = null,
        DateOnly? resolvedDate = null,
        bool clarifyingPurchase = false,
        StationSelection[]? stationSelections = null,
        string? draftRequest = null)
    {
        var previous = _turn.Value;
        var turn = new JourneyTurn(
            purchaseAllowed,
            agreedWindow)
        {
            TextOnly = textOnly,
            State = state,
            Request = request,
            TimePrompt = timePrompt,
            Revision = revision,
            ClarifyingPurchase = clarifyingPurchase,
            ResolvedDate = resolvedDate,
            StationSelections = stationSelections,
            DraftRequest = draftRequest
        };
        _turn.Value = turn;
        try
        {
            var selection = TimetableSessionState.ListNumber(request);
            if (state.ActiveStationChoice is { ResumeRequest: null } choice && selection is > 0 && selection <= choice.Names.Length)
            {
                var stationReply = await LoadStationAsync(choice.Names[selection.Value - 1]);
                if (stationReply.Details is null)
                    stationReply = stationReply with { Choice = choice };
                return new("", TextOnly: choice.TextOnly, Station: stationReply);
            }

            string text;
            if (state.ActiveCard is { } card && (selection ?? ReadSelection(request, state.SelectedNumber)) is { } number)
                text = await SelectFromCardAsync(turn, card, number);
            else
            {
                state.ActiveCard = null;
                state.SelectedNumber = null;
                text = await run();
            }
            // A user-requested preview vetoes purchase; the model's asCard hint cannot replace a receipt.
            var preview = turn.SelectionAttempted || cardRequested;
            if (turn.PurchaseDenied)
                text = request is not null && TicketPurchase.IsBareAffirmation(request)
                    ? "Wat wil je dat ik voor je doe?"
                    : TicketPurchase.OptInPrompt;
            else if (turn.RejectedPurchasePrompt is { } rejected)
                text = rejected;
            else if (turn.InvalidPurchase && turn.Purchases.IsEmpty)
                text = turn.NoDepartures.IsEmpty ? "Er is geen ticket gekocht." : TicketPurchase.NoMatchingJourneys;
            else if (preview && !turn.Purchases.IsEmpty)
                text = "Er is geen ticket gekocht.";
            else if (turn.Purchases.Count > 1)
                text = "Er is geen ticket gekocht. Voor welke reis wil je een dagticket kopen?";

            if (turn.SelectionAttempted)
            {
                if (turn.Selected is { } selected)
                    return new(text, [selected], TextOnly: turn.TextOnly, JourneyAttempted: true);

                if (turn.UpdatedDepartures is { } updated)
                    return new(text, updated, Departures: turn.UpdatedSearch, TextOnly: turn.TextOnly,
                        SelectionUnconfirmed: true, JourneyAttempted: true);

                var notice = turn.SelectionNotice;
                if (notice is not null)
                    text = string.IsNullOrWhiteSpace(text) ? notice : $"{notice}\n{text}";
                return new(text, TextOnly: turn.TextOnly, JourneyAttempted: true);
            }

            if (turn.Station is { Choice.ResumeRequest: not null } clarification)
                return new(text, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted, Station: clarification);

            var purchase = !preview && turn.Purchases.Count == 1 ? turn.Purchases.Keys.Single() : null;
            if (purchase is not null)
            {
                if (turn.HasFailedDepartureCheck(purchase))
                    return new("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.",
                        TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted);
                if (agreedWindow is not null && !purchase.IsWithin(agreedWindow))
                    return new(TimeWindow.InvalidTimePrompt, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted);
                if (request is not null &&
                    await ClarifyStationsAsync(purchase, request, revision?.Kind, stationSelections) is { } stationPrompt)
                    return new(stationPrompt, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted);
                return new(text, Purchase: purchase, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted);
            }

            if (!preview && purchaseAllowed && turn.NoDepartures.Keys.Any(empty =>
                empty.MatchesRequest(request ?? "", turn.ResolvedDate, revision?.Kind, stationSelections) &&
                (agreedWindow is null || empty.IsWithin(agreedWindow))))
                return new(TicketPurchase.NoMatchingJourneys, TextOnly: turn.TextOnly, JourneyAttempted: true);

            if (turn.Station is { } station)
                return new(text, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted, Station: station);

            // shortcut: skip automatic cards for ambiguous multi-search turns; use showJourney to select explicitly.
            if ((cardRequested || turn.AsCard || !turn.PurchaseAttempted && !purchaseAllowed) &&
                turn.Searches.Values.Where(candidate => candidate.Journeys.Count > 0)
                    .Take(2).ToArray() is [var search])
            {
                if (ReadJourneys(search.Journeys) is { } journeys && !journeys.Any(MissingIdentity) &&
                    (!turn.TextOnly || journeys.Length > 1))
                    return new(text, journeys, Departures: journeys.Length > 1 ? search : null, TextOnly: turn.TextOnly,
                        JourneyAttempted: turn.SearchAttempted);
            }

            return new(text, TextOnly: turn.TextOnly, JourneyAttempted: turn.SearchAttempted);
        }
        finally
        {
            _turn.Value = previous;
        }
    }

    // Includes the time and the next Monday, so the model never has to add days or hours itself.
    public string CurrentDateTime()
    {
        var now = BelgianNow();
        var today = DateOnly.FromDateTime(now.DateTime);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var nextMonday = today.AddDays(daysUntilMonday == 0 ? 7 : daysUntilMonday);

        return $"{Day(today)} ({today.ToString("dddd", Dutch)}), het is nu {now:HH:mm:ss}. " +
               $"Volgende maandag: {Day(nextMonday)}. " +
               $"Morgen: {Day(today.AddDays(1))}. Overmorgen: {Day(today.AddDays(2))}.";
    }

    internal DateOnly? ResolvePlainWeekday(string input) =>
        TicketPurchase.ResolvePlainWeekday(input, DateOnly.FromDateTime(BelgianNow().DateTime));

    private DateTimeOffset BelgianNow() => TimeZoneInfo.ConvertTime(time.GetUtcNow(), Belgium);

    public async Task<string> SearchStations(string query, CancellationToken cancellationToken = default, bool offerChoice = false)
    {
        var turn = _turn.Value;
        if (turn is not null)
            turn.SearchAttempted = true;
        var body = await Get($"api/stations?query={Uri.EscapeDataString(query)}", cancellationToken);
        if (offerChoice && turn is { Request: { } input } && ReadStationNames(body) is { Length: > 1 } names)
            turn.Station = new(Choice: new(query, names, input, turn.TextOnly, turn.StationSelections,
                turn.PurchaseAllowed || TicketPurchase.LooksLikePurchaseRequest(input), turn.Revision));
        return body;
    }

    private async Task<string?> ClarifyStationsAsync(TicketPurchase purchase, string request, PurchaseReply? revisionKind,
        StationSelection[]? stationSelections)
    {
        foreach (var (stated, selected) in purchase.StationAliases(request, revisionKind, stationSelections))
        {
            var response = await SearchStations(stated);
            var candidates = ReadStationNames(response)?.Where(name => TicketPurchase.StationMatches(stated, name)).ToArray();
            if (candidates is [var name] && name.Equals(selected, StringComparison.OrdinalIgnoreCase))
                continue;
            if (candidates is { Length: > 1 })
                return $"Welk station bedoel je met ‘{stated}’? Kies uit: {string.Join(", ", candidates)}.";
            return $"Welk station bedoel je met ‘{stated}’? Geef de volledige stationsnaam op.";
        }
        return null;
    }

    public async Task<string> ShowStation(string query, CancellationToken cancellationToken = default)
    {
        if (_turn.Value is not { } turn)
            return "Stationsgegevens kunnen alleen tijdens een chatbeurt worden getoond.";

        var results = await SearchStations(query, cancellationToken);
        turn.Station = ReadStationNames(results) switch
        {
            [var name] => await LoadStationAsync(name, cancellationToken),
            { Length: > 1 } names => new(Choice: new(query, names, null, turn.TextOnly)),
            [] => new(Message: "Ik vond geen station met die naam."),
            _ => new(Message: StationUnavailable)
        };
        return "De toepassing toont de stationsgegevens of de keuzes. Herhaal ze niet en roep showJourney niet aan.";
    }

    private const string StationUnavailable = "Ik kan de stationsgegevens momenteel niet ophalen. Probeer het later opnieuw.";

    private async Task<StationReply> LoadStationAsync(string station, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Belgium).DateTime);
        var timestamp = Uri.EscapeDataString(now.ToString("O", CultureInfo.InvariantCulture));
        var body = await Get($"api/stations/details?station={Uri.EscapeDataString(station)}&now={timestamp}", cancellationToken);
        try
        {
            if (JsonSerializer.Deserialize<StationDetails>(body, JourneyJson) is { } details &&
                details.Name == station &&
                details.Departures.All(item => item is not null && item.TrainNumber.Length > 0 && item.Destination.Length > 0))
                return new(Details: details, Today: today);
        }
        catch (JsonException)
        {
            // An error response or incomplete data cannot supply a station card.
        }
        return new(Message: StationUnavailable);
    }

    private static string[]? ReadStationNames(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<StationMatch[]>(body, JourneyJson)?
                .Where(match => !string.IsNullOrWhiteSpace(match?.Name))
                .Select(match => match.Name).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record StationMatch(string Name);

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
        if (turn is not null)
        {
            if (turn.ResolvedDate is { } resolved)
                date = Day(resolved);
            turn.SearchAttempted = true;
            turn.State.DisplayedTicket = null;
            if (asCard == true)
                turn.AsCard = true;
            if (asCard == false)
                turn.TextOnly = true;
            if (turn.AgreedWindow is { } window && turn.TimePrompt is null)
            {
                if (turn.ClarifyingPurchase)
                    (departAfter, departBefore, arriveAfter, arriveBefore) =
                        (window.DepartAfter, window.DepartBefore, window.ArriveAfter, window.ArriveBefore);
                else
                    arriveBefore = window.ConstrainArrivalBefore(arriveAfter, arriveBefore);
            }
        }

        var now = BelgianNow();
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
        var implicitEndOfDay = !IsAfterMidnight(departAfter) &&
            !IsAfterMidnight(arriveAfter) &&
            !IsAfterMidnight(arriveBefore) &&
            string.IsNullOrWhiteSpace(departBefore) &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            day == today;
        if (implicitEndOfDay)
            departBefore = "24:00";

        return await FetchJourneys(from, to, date, departAfter, departBefore, arriveAfter, arriveBefore,
            limit, cancellationToken, inputKey, implicitEndOfDay);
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
        string? inputKey = null,
        bool implicitEndOfDay = false)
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
                        Clean(departAfter), implicitEndOfDay ? null : Clean(departBefore),
                        Clean(arriveAfter), Clean(arriveBefore)) : null;
                if (journeys.Count == 0)
                {
                    if (purchase is not null)
                        turn.NoDepartures.TryAdd(purchase, 0);
                    purchase = null;
                }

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
            return "De dienstregeling gaf ongeldige reisgegevens terug.";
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

    // shortcut: recognize simple option numbers and route follow-ups; let the model interpret other phrasings.
    private static int? ReadSelection(string? request, int? selectedNumber)
    {
        if (request is null)
            return null;

        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string show = @"(?:toon(?:\s+(?:e{1,2}ns+|even))?|(?:can you )?show(?: me)?)";
        const string route = @"(?:de|die|het|the)\s+(?:route|traject)";
        const string listedOption = @"(?:\s+(?:van|for|of)\s+(?:(?:optie|reis|nummer|option|journey|number)\s+)?(?<number>[0-9]+))?";
        var choice = Regex.Match(request, $@"\A(?:{show}\s+)?(?<number>[0-9]+)[.!?]?\z", options);
        var routeRequest = Regex.Match(request,
            $@"\A(?:{show}\s+{route}{listedOption}|(?:kan|kun)\s+(?:je|jij)(?:\s+me)?\s+{route}{listedOption}\s+tonen)[.!?]?\z",
            options);
        var numberText = choice.Success ? choice.Groups["number"].Value : routeRequest.Groups["number"].Value;
        if (int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return number;

        return routeRequest.Success && numberText.Length == 0 || TicketPurchase.IsBareAffirmation(request)
            ? selectedNumber
            : null;
    }

    private async Task<string> SelectFromCardAsync(JourneyTurn turn, DeparturesCard card, int number)
    {
        if (number < 1 || number > card.JourneyIdentities.Length)
            return "Kies een reisnummer dat op de kaart staat.";

        turn.State.SelectedNumber = number;
        if (await RefreshSearchAsync(card.Search, card.Search.Limit, default) is not { } search)
            return "Ik kon de gekozen reis niet bevestigen. Probeer het opnieuw.";

        turn.TextOnly = card.TextOnly;
        turn.Searches[card.Reference] = search;
        await ShowJourney(card.Reference, number, fromEarlierCard: true, departuresCardReference: card.Reference);

        return turn.Selected is not null || turn.UpdatedDepartures is not null || turn.SelectionNotice is not null
            ? ""
            : "Ik kon de gekozen reis niet bevestigen. Probeer het opnieuw.";
    }

    private async Task<JourneySearch?> RefreshSearchAsync(JourneySearch search, int limit, CancellationToken cancellationToken)
    {
        var body = await Get($"{search.Query}&limit={limit}{search.TimeFilters}", cancellationToken);
        try
        {
            return ParseJourneyResponse(body) is { } result && result["journeys"] is JsonArray journeys
                ? search with { Journeys = journeys, Total = ReadTotal(result), Limit = limit }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<string> ShowJourney(string searchId, int number, bool fromEarlierCard = false,
        string? departuresCardReference = null, CancellationToken cancellationToken = default)
    {
        if (_turn.Value is not { } turn)
            return "Een reis kan alleen tijdens een chatbeurt worden getoond.";

        turn.SelectionAttempted = true;
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) || number < 1)
            return "Kies een geldig reisnummer uit een resultaat van findJourneys in deze beurt.";

        JourneyDetails? selected;
        if (fromEarlierCard || departuresCardReference is not null)
        {
            var cards = turn.State.Cards;
            var card = departuresCardReference is { } reference
                ? cards.FirstOrDefault(candidate => candidate.Reference == reference)
                : cards.Count == 1 ? cards[0] : null;
            if (departuresCardReference is not null && card is null)
                return "De eerdere vertrekkaart is verlopen. Vraag de reiziger om opnieuw te zoeken.";

            if (card is null)
                return "De eerdere vertrekkaart kon niet aan deze zoekopdracht worden gekoppeld. Vraag welke kaart de reiziger bedoelt.";

            if (card.Search.Key != search.Key)
            {
                if (card.Search.InputKey != search.InputKey)
                    return "De eerdere vertrekkaart kon niet aan deze zoekopdracht worden gekoppeld. Vraag welke kaart de reiziger bedoelt.";

                if (await RefreshSearchAsync(card.Search, search.Limit, cancellationToken) is not { } refreshed)
                    return Unverified();
                search = refreshed;
            }

            if (number > card.JourneyIdentities.Length)
                return "Vraag de reiziger om een geldig reisnummer van de eerdere vertrekkaart te kiezen.";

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
            }

            if (selected is null)
            {
                if (total != journeys.Count)
                    return Unverified();
                if (journeys.Count == 0)
                {
                    turn.State.DisplayedTicket = null;
                    turn.SelectionNotice = "Ik kon de gekozen reis niet bevestigen omdat de bijgewerkte zoekopdracht geen passende vertrektijden opleverde.";
                    return "Geen vertrektijden passen bij de bijgewerkte zoekopdracht. Meld dat de gekozen reis niet kon worden bevestigd.";
                }
                if (ReadJourneys(journeys) is not { } updated)
                    return "Deze reis heeft geen geldige stationsgegevens. Leg uit dat het traject niet kan worden getoond.";
                if (original.Any(leg => !leg.HasIdentity) ||
                    updated.Any(MissingIdentity))
                    return Unverified();
                turn.UpdatedDepartures = updated;
                turn.UpdatedSearch = search with { Total = total };
                return "De gekozen reis kon niet worden bevestigd op basis van de bijgewerkte resultaten. De bot toont de bijgewerkte vertrektijden. Vraag de reiziger om opnieuw te kiezen zonder te beweren dat de reis niet meer rijdt.";
            }
        }
        else
        {
            if (number > search.Journeys.Count)
                return "Kies een geldig reisnummer uit een resultaat van findJourneys in deze beurt.";
            selected = ReadJourney(search.Journeys[number - 1]);
        }

        if (selected is null || MissingIdentity(selected))
            return "Deze reis heeft geen geldige stationsgegevens. Leg uit dat het traject niet kan worden getoond.";

        turn.Selected = selected;
        return turn.TextOnly
            ? "De bot toont de gekozen reis als gewone tekst."
            : "De bot toont de gekozen reis op een kaart.";

        string Unverified()
        {
            turn.SelectionNotice = "Ik kon de gekozen reis niet verifiëren op basis van de bijgewerkte resultaten.";
            return SelectionUnverified;
        }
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
            return "Geen passende reiszoekopdracht in deze beurt. Er is geen ticket gekocht.";
        if ((turn.Request is { } reply && TicketPurchase.IsBareAffirmation(reply)) ||
            !turn.PurchaseAllowed && !proposeIfNeeded)
        {
            turn.PurchaseDenied = true;
            return TicketPurchase.OptInPrompt;
        }
        if (string.IsNullOrEmpty(searchId) || !turn.Searches.TryGetValue(searchId, out var search) ||
            search.Purchase is not { } purchase)
        {
            turn.InvalidPurchase = true;
            return "Geen passende reiszoekopdracht in deze beurt. Er is geen ticket gekocht.";
        }
        var rejected = turn.TimePrompt;
        if (rejected is null && turn.Request is { } input &&
            (!purchase.MatchesRequest(input, turn.ResolvedDate, turn.Revision?.Kind, turn.StationSelections) ||
             (turn.DraftRequest is { } draft && !purchase.MatchesDraftRoute(draft, input)) ||
             (turn.Revision is { } change && !purchase.MatchesRevision(change.Ticket, change.Kind))))
            rejected = purchase.ConfirmationPrompt;
        if (rejected is not null)
        {
            turn.RejectedPurchasePrompt ??= rejected;
            return rejected;
        }
        if (turn.Request is { } request && turn.Revision is null && !proposeIfNeeded &&
            !TicketPurchase.HasStatedRoute(request) && !purchase.IsPurchaseCommand(request))
        {
            turn.PurchaseDenied = true;
            return TicketPurchase.OptInPrompt;
        }

        turn.Purchases.TryAdd(purchase, 0);
        return "De aankoop is aangevraagd maar nog niet uitgevoerd. Zeg niet dat het ticket gekocht is.";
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
        if (original.Any(leg => !leg.HasIdentity))
            return null;

        foreach (var node in journeys)
        {
            if (ReadJourney(node) is { } candidate &&
                candidate.Legs.Select(JourneyLegIdentity.FromLeg).SequenceEqual(original))
                return candidate;
        }

        return null;
    }

    private static bool MissingIdentity(JourneyDetails journey) =>
        journey.Legs.Any(leg => !JourneyLegIdentity.FromLeg(leg).HasIdentity);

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
        public bool PurchaseAttempted => PurchaseDenied || InvalidPurchase || RejectedPurchasePrompt is not null || !Purchases.IsEmpty;
        public string? RejectedPurchasePrompt { get; set; }
        public TimeWindow? AgreedWindow { get; } = agreedWindow;
        public string? Request { get; init; }
        public string? DraftRequest { get; init; }
        public StationSelection[]? StationSelections { get; init; }
        public string? TimePrompt { get; init; }
        public (TicketPurchase Ticket, PurchaseReply Kind)? Revision { get; init; }
        public DateOnly? ResolvedDate { get; init; }
        public bool ClarifyingPurchase { get; init; }
        public ConcurrentDictionary<string, JourneySearch> Searches { get; } = new();
        public required TimetableSessionState State { get; init; }
        public ConcurrentDictionary<TicketPurchase, byte> Purchases { get; } = new();
        public ConcurrentDictionary<TicketPurchase, byte> NoDepartures { get; } = new();
        public JourneyDetails? Selected { get; set; }
        public JourneyDetails[]? UpdatedDepartures { get; set; }
        public JourneySearch? UpdatedSearch { get; set; }
        public bool SelectionAttempted { get; set; }
        public bool SearchAttempted { get; set; }
        public bool AsCard { get; set; }
        public bool TextOnly { get; set; }
        public string? SelectionNotice { get; set; }
        public StationReply? Station { get; set; }

        public bool HasFailedDepartureCheck(TicketPurchase purchase) =>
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
            return "De dienstregeling is niet bereikbaar. Vraag de reiziger om het later opnieuw te proberen.";
        }
    }
}

internal sealed class TimetableSessionState
{
    private const int MaxRememberedCards = 10;
    private readonly List<DeparturesCard> _cards = [];

    public IReadOnlyList<DeparturesCard> Cards => _cards;
    public DeparturesCard? ActiveCard { get; set; }
    public int? SelectedNumber { get; set; }
    public StationChoice? ActiveStationChoice { get; set; }
    public TicketPurchase? DisplayedTicket { get; set; }
    public bool DisplayedTicketHasMultipleDates { get; set; }

    public static int? ListNumber(string? input)
    {
        if (string.IsNullOrEmpty(input)) return null;
        var digits = input[0] is '+' or '-' ? input.AsSpan(1) : input.AsSpan();
        if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9')) return null;
        return int.TryParse(input, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }

    public void ClearSelection()
    {
        ActiveCard = null;
        SelectedNumber = null;
        ActiveStationChoice = null;
    }

    public void Remember(string reference, JourneySearch search, ReadOnlySpan<JourneyDetails> journeys, bool textOnly)
    {
        var identities = new JourneyLegIdentity[journeys.Length][];
        for (var index = 0; index < journeys.Length; index++)
            identities[index] = journeys[index].Legs.Select(JourneyLegIdentity.FromLeg).ToArray();
        var card = new DeparturesCard(reference, search with { Journeys = new JsonArray(), Total = null }, identities, textOnly);
        _cards.Add(card);
        ActiveStationChoice = null;
        ActiveCard = card;
        SelectedNumber = null;
        if (_cards.Count > MaxRememberedCards)
            _cards.RemoveAt(0);
    }
}

internal sealed record StationChoice(string Query, string[] Names, string? ResumeRequest, bool TextOnly,
    StationSelection[]? Selections = null, bool ContinuesPurchase = false,
    (TicketPurchase Ticket, PurchaseReply Kind)? Revision = null);
internal sealed record StationSelection(string Query, string Name);
internal sealed record TimetableReply(string Text, JourneyDetails[]? CardJourneys = null, TicketPurchase? Purchase = null,
    JourneySearch? Departures = null, bool TextOnly = false, bool SelectionUnconfirmed = false, bool JourneyAttempted = false,
    StationReply? Station = null);
internal sealed record StationReply(StationChoice? Choice = null, StationDetails? Details = null,
    DateOnly Today = default, string? Message = null);
internal sealed record StationDetails(string Name, JourneyPhoto Photo, StationDeparture[] Departures,
    bool HasMoreDepartures, string[] EstimatedNeighbours, string? DepartureCoverage = null);
internal sealed record StationDeparture(DateTime Departure, string TrainNumber, string Destination);

internal sealed record JourneySearch(string Key, string InputKey, JsonArray Journeys, int? Total, string Query, string TimeFilters, int Limit, TicketPurchase? Purchase);

internal sealed record DeparturesCard(string Reference, JourneySearch Search, JourneyLegIdentity[][] JourneyIdentities, bool TextOnly);

internal readonly record struct JourneyLegIdentity(
    string From, string To,
    string? GtfsTripId, DateOnly? ServiceDate, int? BoardingStopSequence, int? AlightingStopSequence)
{
    public bool HasIdentity => !string.IsNullOrWhiteSpace(GtfsTripId) &&
        ServiceDate is not null && BoardingStopSequence is not null && AlightingStopSequence is not null;

    public static JourneyLegIdentity FromLeg(JourneyLeg leg) =>
        new(leg.From, leg.To, leg.GtfsTripId, leg.ServiceDate,
            leg.BoardingStopSequence, leg.AlightingStopSequence);
}
