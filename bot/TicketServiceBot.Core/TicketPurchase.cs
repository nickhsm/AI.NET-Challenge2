using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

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
    public const string OptInPrompt = "Er is geen ticket gekocht. Begin je aankoopverzoek met ‘Koop een dagticket’ of ‘Buy a day ticket’.";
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
            return $"Er is geen ticket gekocht. Bevestig eerst dit concrete traject: {From} → {To} op {date}. " +
                   $"Zeg bijvoorbeeld ‘Koop een dagticket van {From} naar {To} op {date}’.";
        }
    }

    // shortcut: binds explicit Dutch/English route and date wording; unparsed phrasings fall back to the model's search.
    public bool MatchesRequest(string input)
    {
        var route = RoutePattern.Match(input);
        if (!route.Success)
            route = ReverseRoutePattern.Match(input);
        if (route.Success &&
            (!StationMatches(route.Groups["from"].Value, From) || !StationMatches(route.Groups["to"].Value, To)))
            return false;
        if (!route.Success && RouteWords.IsMatch(input))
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

    public static string FormatResult(AccountGuard.ToolResult result)
    {
        if ((int?)result.StatusCode is >= 500)
            return UnknownOutcome;

        try
        {
            if (result.IsSuccess)
            {
                var receipt = JsonSerializer.Deserialize<Receipt>(result.Payload, JsonSerializerOptions.Web);
                return receipt is { Date: { } date } && !string.IsNullOrWhiteSpace(receipt.Id) &&
                    !string.IsNullOrWhiteSpace(receipt.From) && !string.IsNullOrWhiteSpace(receipt.To)
                    ? $"Dagticket {receipt.Id} gekocht: {receipt.From} → {receipt.To} op {date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}."
                    : MissingReceipt;
            }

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

    private const string RouteEnd = @"(?=\s+(?:(?:tussen|between)\s+\d{1,2}:|(?:op|on|voor|for|na|after|vanaf|tot|om|at|tegen|by|rond|around)\b)|[,.!?;]|$)";

    private static readonly Regex RoutePattern = new(
        @"\b(?:van\s+(?<from>.+?)\s+naar|from\s+(?<from>.+?)\s+to)\s+(?<to>.+?)" + RouteEnd,
        IntentOptions);

    private static readonly Regex ReverseRoutePattern = new(
        @"\b(?:naar\s+(?<to>.+?)\s+(?:vanuit|van)|to\s+(?<to>.+?)\s+from)\s+(?<from>.+?)" + RouteEnd,
        IntentOptions);

    private static readonly Regex RouteWords = new(@"\b(?:van|naar|vanuit|from|to)\b", IntentOptions);

    private const string MonthNames = "januari|februari|maart|april|mei|juni|juli|augustus|september|oktober|november|december|january|february|march|may|june|july|august|october";
    private const string MonthAbbreviations = "jan|feb|mrt|mar|apr|jun|jul|aug|sept|sep|okt|oct|nov|dec";
    private const string AnyMonth = MonthNames + "|" + MonthAbbreviations;

    private static readonly Regex DatePattern = new(
        @"\b(?:(?<day>\d{1,2})\s+(?<month>" + MonthNames + @")\s+(?<year>\d{4})|(?<isoYear>\d{4})-(?<isoMonth>\d{2})-(?<isoDay>\d{2})|(?<numDay>\d{1,2})[/-](?<numMonth>\d{1,2})[/-](?<numYear>\d{4}))\b",
        IntentOptions);

    private static readonly Regex UnresolvedDatePattern = new(
        @"\b(?:\d{1,2}\s+(?:" + AnyMonth + @")(?:\s+\d{2,4})?|(?:" + AnyMonth + @")(?:\s+\d{2,4})?|" +
        @"\d{1,2}[/-]\d{1,2}(?:[/-]\d{2,4})?|\d{4}-\d{1,2}(?:-\d{1,2})?|" +
        @"morgen|overmorgen|vandaag|vanavond|vanmiddag|tomorrow|today|tonight|" +
        @"maandag|dinsdag|woensdag|donderdag|vrijdag|zaterdag|zondag|monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
        IntentOptions);

    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["januari"] = 1, ["january"] = 1,
        ["februari"] = 2, ["february"] = 2,
        ["maart"] = 3, ["march"] = 3,
        ["april"] = 4,
        ["mei"] = 5, ["may"] = 5,
        ["juni"] = 6, ["june"] = 6,
        ["juli"] = 7, ["july"] = 7,
        ["augustus"] = 8, ["august"] = 8,
        ["september"] = 9,
        ["oktober"] = 10, ["october"] = 10,
        ["november"] = 11,
        ["december"] = 12
    };

    private static bool StationMatches(string stated, string actual)
    {
        var expected = NormalizeStation(stated);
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

    // shortcut: recognize simple imperatives, not general intent; use a structured purchase action if broader phrasing is needed.
    public static bool IsExplicitRequest(string input) =>
        Regex.IsMatch(input, @"\A(?:koop\s+(?:(?:een|dit|dat|het)\s+)?(?:dag)?ticket|buy\s+(?:(?:a|this|that|the)\s+)?(?:day\s+)?ticket)\b", IntentOptions) &&
        !Regex.IsMatch(input, @"[?,;\r\n]|[.!]\s+|\b(?:niet|geen|nooit|niets|zonder|tenzij|als|eerst|bekijk|toon|vergelijk|wacht|annuleer|grapje|zodra|wanneer|nadat|bevestig\w*|goedkeur\w*|not|never|no|without|unless|if|first|show|browse|compare|wait|cancel|kidding|don['’]t|once|when(?:ever)?|confirm\w*|approv\w*)\b", IntentOptions);
}
