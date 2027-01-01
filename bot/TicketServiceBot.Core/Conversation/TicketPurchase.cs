using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core.Conversation;

internal sealed record TicketPurchase(
    string From,
    string To,
    DateOnly Date,
    string? DepartAfter = null,
    string? DepartBefore = null,
    string? ArriveAfter = null,
    string? ArriveBefore = null)
{
    public const string ToolName = "buyTicket";
    public const string OptInPrompt = "Er is geen ticket gekocht. Welk dagticket wil je kopen?";
    private const string MissingReceipt = "De ticketdienst bevestigde de aankoop, maar stuurde geen bruikbaar aankoopbewijs. Koop het ticket niet opnieuw zonder dit te controleren.";
    private const string UnknownOutcome = "De ticketdienst kon de aankoop niet bevestigen. Het ticket is mogelijk wel gekocht; koop het niet opnieuw zonder dit te controleren.";
    private const string FailedPurchase = "Het ticket is niet gekocht. De ticketdienst heeft de aankoop geweigerd.";
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private TimeWindow Window => new(DepartAfter, DepartBefore, ArriveAfter, ArriveBefore);

    public bool HasTimeWindow => Window.HasTimeWindow;

    public bool SameRouteAndDate(TicketPurchase other) => Date == other.Date &&
        StringComparer.OrdinalIgnoreCase.Equals(From, other.From) &&
        StringComparer.OrdinalIgnoreCase.Equals(To, other.To);

    public string ConfirmationPrompt
    {
        get
        {
            var date = Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            return $"Er is geen ticket gekocht. Het gevonden traject is {From} → {To} op {date}. " +
                   "Geef de juiste vertrek- en aankomststations en de volledige reisdatum op om verder te gaan.";
        }
    }

    public string ProposalPrompt()
    {
        var date = Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        return $"Er is geen ticket gekocht. Dagticket: {From} → {To} op {date}{ProposalTimes()}. Wil je dit dagticket kopen?";
    }

    private string ProposalTimes() => string.Concat(
            Window.IsExactDeparture ? $"; vertrek om {DepartAfter}" : string.Concat(
                DepartAfter is null ? "" : $"; vertrek vanaf {DepartAfter}",
                DepartBefore is null ? "" : $"; vertrek voor {DepartBefore}"),
            ArriveAfter is null ? "" : $"; aankomst vanaf {ArriveAfter}",
            ArriveBefore is null ? "" : $"; aankomst uiterlijk {ArriveBefore}");

    public string ProposalCard() => TicketToolbox.ProposalCard(From, To, Date, ProposalTimes());

    public static string ReceiptCard(string payload)
    {
        var receipt = JsonSerializer.Deserialize<Receipt>(payload, JsonSerializerOptions.Web)!;
        return TicketToolbox.ReceiptCard(receipt.Id!, receipt.From!, receipt.To!, receipt.Date!.Value);
    }

    public string DayTicketExplanation() =>
        $"Ja. Het voorgestelde ticket voor {From} → {To} op {Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} " +
        "is een dagticket. Je mag die dag tussen deze stations reizen, ongeacht welke trein je neemt. " +
        "Wil je dit dagticket kopen?";

    // shortcut: binds explicit Dutch/English route and date wording; unparsed phrasings fall back to the model's search.
    public bool MatchesRequest(string input, StationSelection[]? selections = null)
    {
        var routeText = TimeWindow.WithoutExpressions(input);
        var route = MatchRoute(routeText);
        if (route.Success &&
            (!StationMatches(route.Groups["from"].Value, From, selections) ||
             !StationMatches(route.Groups["to"].Value, To, selections)))
            return false;
        if (!route.Success && RouteWords.IsMatch(routeText))
            return false;
        if (selections is not null && selections.Any(selection =>
                !StringComparer.OrdinalIgnoreCase.Equals(selection.Name, From) &&
                !StringComparer.OrdinalIgnoreCase.Equals(selection.Name, To)))
            return false;

        var dates = ParseDates(input);
        if (dates.Count > 0)
            return dates.Contains(Date);

        return !DatePattern.IsMatch(input) && !UnresolvedDatePattern.IsMatch(input);
    }

    // True when every journey matching this purchase also falls inside the requested window.
    public bool IsWithin(TicketPurchase window) => Window.IsWithin(window.Window);
    public bool IsWithin(TimeWindow window) => Window.IsWithin(window);

    public JsonElement ToRequest(Guid operationId) => JsonSerializer.SerializeToElement(new
    {
        from = From,
        to = To,
        date = Date,
        departAfter = DepartAfter,
        departBefore = DepartBefore,
        arriveAfter = ArriveAfter,
        arriveBefore = ArriveBefore,
        operationId
    }, RequestJson);

    public static string FormatResult(AccountGuard.ToolResult result, bool retryPurchase, out bool retryable)
    {
        retryable = true;
        if ((int?)result.StatusCode is >= 500 || result.StatusCode is HttpStatusCode.RequestTimeout ||
            (retryPurchase && result.StatusCode is HttpStatusCode.TooManyRequests))
            return UnknownOutcome;

        try
        {
            if (result.IsSuccess)
            {
                var receipt = JsonSerializer.Deserialize<Receipt>(result.Payload, JsonSerializerOptions.Web);
                if (receipt is not { Date: { } date } || string.IsNullOrWhiteSpace(receipt.Id) ||
                    string.IsNullOrWhiteSpace(receipt.From) || string.IsNullOrWhiteSpace(receipt.To))
                    return MissingReceipt;

                retryable = false;
                return $"Dagticket {receipt.Id} gekocht: {receipt.From} → {receipt.To} op {date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}.";
            }

            retryable = false;
            return JsonSerializer.Deserialize<Problem>(result.Payload, JsonSerializerOptions.Web)?.Title switch
            {
                "invalid-ticket" => "Er is geen ticket gekocht: geef een vertrekstation, aankomststation en reisdatum op.",
                "invalid-time" => "Er is geen ticket gekocht: de vertrektijd is ongeldig.",
                "no-journey" => "Er is geen ticket gekocht: er rijdt geen treinverbinding tussen deze stations op die datum.",
                "unknown-station" => "Er is geen ticket gekocht: een van de stations is onbekend.",
                "outside-coverage" => "Er is geen ticket gekocht: voor die datum is er geen dienstregeling beschikbaar.",
                "timetable-empty" => "Er is geen ticket gekocht: de dienstregeling is niet beschikbaar.",
                _ => FailedPurchase
            };
        }
        catch (JsonException)
        {
            return result.IsSuccess ? MissingReceipt : FailedPurchase;
        }
    }

    private sealed record Receipt(string? Id, string? From, string? To, DateOnly? Date);
    private sealed record Problem(string? Title);

    public bool Equals(TicketPurchase? other) => other is not null && SameRouteAndDate(other) &&
        StringComparer.Ordinal.Equals(DepartAfter, other.DepartAfter) &&
        StringComparer.Ordinal.Equals(DepartBefore, other.DepartBefore) &&
        StringComparer.Ordinal.Equals(ArriveAfter, other.ArriveAfter) &&
        StringComparer.Ordinal.Equals(ArriveBefore, other.ArriveBefore);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Date);
        hash.Add(From, StringComparer.OrdinalIgnoreCase);
        hash.Add(To, StringComparer.OrdinalIgnoreCase);
        hash.Add(DepartAfter, StringComparer.Ordinal);
        hash.Add(DepartBefore, StringComparer.Ordinal);
        hash.Add(ArriveAfter, StringComparer.Ordinal);
        hash.Add(ArriveBefore, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    private const RegexOptions IntentOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string RouteEnd = @"(?=\s+(?:op|on|voor|for|na|after|vanaf|tot|om|at|tegen|by|rond|around)\b|[,.!?;]|\s*$)";

    private static readonly Regex RoutePattern = new(
        @"\b(?:van\s+(?<from>.+?)\s+naar|from\s+(?<from>.+?)\s+to)\s+(?<to>.+?)" + RouteEnd,
        IntentOptions);

    private static readonly Regex ReverseRoutePattern = new(
        @"\b(?:naar\s+(?<to>.+?)\s+(?:vanuit|van)|to\s+(?<to>.+?)\s+from)\s+(?<from>.+?)" + RouteEnd,
        IntentOptions);

    private static readonly Regex RouteWords = new(@"\b(?:van|naar|vanuit|from|to)\b", IntentOptions);

    private static Match MatchRoute(string input)
    {
        var route = RoutePattern.Match(input);
        return route.Success ? route : ReverseRoutePattern.Match(input);
    }

    private const string MonthNames = "januari|februari|maart|april|mei|juni|juli|augustus|september|oktober|november|december|january|february|march|may|june|july|august|october";
    private const string MonthAbbreviations = "jan|feb|mrt|mar|apr|jun|jul|aug|sept|sep|okt|oct|nov|dec";
    private const string AnyMonth = MonthNames + "|" + MonthAbbreviations;

    private static readonly Regex DatePattern = new(
        @"\b(?:(?<day>[0-9]{1,2})\s+(?<month>" + MonthNames + @")\s+(?<year>[0-9]{4})|(?<isoYear>[0-9]{4})-(?<isoMonth>[0-9]{2})-(?<isoDay>[0-9]{2})|(?<numDay>[0-9]{1,2})[/-](?<numMonth>[0-9]{1,2})[/-](?<numYear>[0-9]{4}))\b",
        IntentOptions);

    private static readonly Regex UnresolvedDatePattern = new(
        @"\b(?:\d{1,2}\s+(?:" + AnyMonth + @")(?:\s+\d{2,4})?|(?:" + AnyMonth + @")(?:\s+\d{2,4})?|" +
        @"\d{1,2}[/-]\d{1,2}(?:[/-]\d{2,4})?|\d{4}-\d{1,2}(?:-\d{1,2})?|" +
        @"morgen|overmorgen|vandaag|vanavond|vanmiddag|tomorrow|today|tonight|" +
        @"maandag|dinsdag|woensdag|donderdag|vrijdag|zaterdag|zondag|monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
        IntentOptions);

    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["januari"] = 1,
        ["january"] = 1,
        ["februari"] = 2,
        ["february"] = 2,
        ["maart"] = 3,
        ["march"] = 3,
        ["april"] = 4,
        ["mei"] = 5,
        ["may"] = 5,
        ["juni"] = 6,
        ["june"] = 6,
        ["juli"] = 7,
        ["july"] = 7,
        ["augustus"] = 8,
        ["august"] = 8,
        ["september"] = 9,
        ["oktober"] = 10,
        ["october"] = 10,
        ["november"] = 11,
        ["december"] = 12
    };

    private static bool StationMatches(string stated, string actual, StationSelection[]? selections)
    {
        var expected = NormalizeStation(stated);
        var selected = selections?.LastOrDefault(selection =>
            StringComparer.OrdinalIgnoreCase.Equals(NormalizeStation(selection.Query), expected));
        if (selected is not null)
            return StringComparer.OrdinalIgnoreCase.Equals(selected.Name, actual);

        var actualName = NormalizeStation(actual);
        return string.Equals(actualName, expected, StringComparison.OrdinalIgnoreCase) ||
               actualName.StartsWith(expected + " ", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeStation(string value) =>
        Regex.Replace(value.Replace('-', ' '), @"\s+", " ").Trim();

    private static List<DateOnly> ParseDates(string input)
    {
        var dates = new List<DateOnly>();
        foreach (Match match in DatePattern.Matches(input))
        {
            int year, month, day;
            if (match.Groups["day"].Success && Months.TryGetValue(match.Groups["month"].Value, out month))
            {
                year = int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
                day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
            }
            else if (match.Groups["isoYear"].Success)
            {
                year = int.Parse(match.Groups["isoYear"].Value, CultureInfo.InvariantCulture);
                month = int.Parse(match.Groups["isoMonth"].Value, CultureInfo.InvariantCulture);
                day = int.Parse(match.Groups["isoDay"].Value, CultureInfo.InvariantCulture);
            }
            else
            {
                year = int.Parse(match.Groups["numYear"].Value, CultureInfo.InvariantCulture);
                month = int.Parse(match.Groups["numMonth"].Value, CultureInfo.InvariantCulture);
                day = int.Parse(match.Groups["numDay"].Value, CultureInfo.InvariantCulture);
            }

            if (year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 &&
                day <= DateTime.DaysInMonth(year, month))
                dates.Add(new DateOnly(year, month, day));
        }

        return dates;
    }

    private const string DutchTicket = @"(?:(?:een|dit|dat|het)[ \t]+)?(?:dag)?ticket";

    private static readonly Regex PurchaseInstruction = new(
        $@"\A(?:koop[ \t]+{DutchTicket}|buy[ \t]+(?:(?:a|this|that|the)[ \t]+)?(?:day[ \t]+)?ticket)\b",
        IntentOptions);

    private static readonly Regex PolitePurchaseRequest = new(
        $@"\Akoop[ \t]+(?:alsjeblieft|alstublieft)[ \t]+{DutchTicket}\b",
        IntentOptions);

    private static readonly Regex BuyReferencedTicket = new(
        @"\A(?:koop het(?: dan)?|ik wil het kopen|buy it|i want to buy it)[.!]?\z", IntentOptions);

    public static bool LooksLikeConfirmation(string input)
    {
        var command = input.TrimEnd('.', '!').TrimEnd();
        return BuyReferencedTicket.IsMatch(input) ||
               command.Equals("Bevestig aankoop", StringComparison.OrdinalIgnoreCase) ||
               command.Equals("Ik bevestig", StringComparison.OrdinalIgnoreCase) ||
               command.Equals("I confirm", StringComparison.OrdinalIgnoreCase);
    }

    public static bool StartsPurchaseRequest(string input) =>
        PurchaseInstruction.IsMatch(input) || PolitePurchaseRequest.IsMatch(input);
    public static bool HasStatedRoute(string input) => MatchRoute(input).Success;
    public static string WithoutDates(string input) => DatePattern.Replace(input, " ");

    // shortcut: handles a small command grammar; other wording requires a separate confirmation.
    public bool IsPurchaseCommand(string input, bool requireExactItinerary)
    {
        if (input.EndsWith('.') || input.EndsWith('!'))
            input = input[..^1].TrimEnd();
        if (input.Contains('\n') || input.Contains('\r') ||
            PurchaseInstruction.Match(input) is not { Success: true } instruction)
            return false;

        var details = TimeWindow.TrimTrailingExpressions(input)[instruction.Length..].TrimStart();
        if (details.Equals("voor vroeger", StringComparison.OrdinalIgnoreCase))
            return !requireExactItinerary;

        var route = MatchRoute(details);
        if (route.Success && route.Index == 0)
        {
            if (requireExactItinerary &&
                (!StringComparer.OrdinalIgnoreCase.Equals(route.Groups["from"].Value.Trim(), From) ||
                 !StringComparer.OrdinalIgnoreCase.Equals(route.Groups["to"].Value.Trim(), To)))
                return false;
            details = details[route.Length..].TrimStart();
        }
        else if (requireExactItinerary)
            return false;

        if (details.Length == 0)
            return !requireExactItinerary;

        var datePrefix = Regex.Match(details, @"\A(?:op|on|voor|for)\s+", IntentOptions);
        return datePrefix.Success && DatePattern.Match(details, datePrefix.Length) is { Success: true } date &&
               date.Index == datePrefix.Length && date.Index + date.Length == details.Length &&
               ParseDates(details) is [var travelDate] && travelDate == Date;
    }
}
