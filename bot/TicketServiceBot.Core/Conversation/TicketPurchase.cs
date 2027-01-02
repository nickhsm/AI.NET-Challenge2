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
    public const string NoMatchingJourneys = "Er zijn geen passende reizen. Wil je een ander tijdstip of een andere datum proberen?";
    private const string MissingReceipt = "De ticketdienst bevestigde de aankoop, maar stuurde geen bruikbaar aankoopbewijs. Koop het ticket niet opnieuw zonder dit te controleren.";
    private const string UnknownOutcome = "De ticketdienst kon de aankoop niet bevestigen. Het ticket is mogelijk wel gekocht; koop het niet opnieuw zonder dit te controleren.";
    private const string FailedPurchase = "Het ticket is niet gekocht. De ticketdienst heeft de aankoop geweigerd.";
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public TimeWindow Window => new(DepartAfter, DepartBefore, ArriveAfter, ArriveBefore);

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

    private string TravelDateWithAvailability() =>
        Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ProposalTimes();

    private string ProposalTimes() => string.Concat(
            Window.IsExactDeparture ? $"; vertrek om {DepartAfter}" : string.Concat(
                DepartAfter is null ? "" : $"; vertrek vanaf {DepartAfter}",
                DepartBefore is null ? "" : $"; vertrek voor {DepartBefore}"),
            ArriveAfter is null ? "" : $"; aankomst vanaf {ArriveAfter}",
            ArriveBefore is null ? "" : $"; aankomst uiterlijk {ArriveBefore}");

    public string ProposalPrompt() =>
        $"Er is geen ticket gekocht. Dagticket: {From} → {To} op {TravelDateWithAvailability()}. Wil je dit dagticket kopen?";

    public string ProposalCard(string? status) => TicketToolbox.ProposalCard(From, To, Date, ProposalTimes(), status);

    public static string ReceiptCard(string payload)
    {
        var receipt = JsonSerializer.Deserialize<Receipt>(payload, JsonSerializerOptions.Web)!;
        return TicketToolbox.ReceiptCard(receipt.Id!, receipt.From!, receipt.To!, receipt.Date!.Value);
    }

    public string DayTicketExplanation() =>
        $"Ja. Het voorgestelde ticket voor {From} → {To} op {TravelDateWithAvailability()} " +
        "is een dagticket. Je mag die dag tussen deze stations reizen, ongeacht welke trein je neemt. " +
        "Wil je dit dagticket kopen?";

    // shortcut: binds explicit Dutch/English route and date wording; unparsed phrasings fall back to the model's search.
    public bool MatchesRequest(string input, DateOnly? resolvedDate = null, PurchaseReply? revisionKind = null,
        StationSelection[]? selections = null)
    {
        var routeText = TimeWindow.WithoutExpressions(input);
        if (revisionKind is PurchaseReply.ChangeOrigin or PurchaseReply.ChangeDestination &&
            ReadReplacementStation(input, revisionKind.Value) is null)
            return false;

        var stations = StatedStations(routeText, revisionKind).ToArray();
        if (stations.Any(station => !StationMatches(station.Stated, station.Selected, selections)) ||
            selections is not null && selections.Any(selection => !SameStation(selection.Name, From) && !SameStation(selection.Name, To)))
            return false;
        if (stations.Length == 0 && revisionKind is null && RouteWords.IsMatch(routeText))
            return false;

        if (resolvedDate is { } resolved)
            return Date == resolved;

        if (ReadExplicitDate(input) is { } explicitDate)
            return Date == explicitDate;

        return !MentionsDate(input);
    }

    public bool MatchesApprovalReference(string input)
    {
        var route = MatchRoute(TimeWindow.WithoutExpressions(input));
        if (route.Success &&
            (!StationMatches(route.Groups["from"].Value, From) ||
             !StationMatches(route.Groups["to"].Value, To)))
            return false;
        if (HasModifiedWeekday(input))
            return false;
        if (DatePattern.IsMatch(input))
            return ReadExplicitDate(input) == Date;
        return !UnresolvedDatePattern.IsMatch(input) || ResolvePlainWeekday(input, Date) == Date;
    }

    public bool MatchesDraftRoute(string draft, string clarification)
    {
        var route = MatchRoute(TimeWindow.WithoutExpressions(draft));
        if (!route.Success)
            return true;

        return (MentionsStation(clarification, From) || StationMatches(route.Groups["from"].Value, From)) &&
            (MentionsStation(clarification, To) || StationMatches(route.Groups["to"].Value, To));
    }

    private static bool MentionsStation(string input, string station) =>
        Regex.IsMatch(input, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(station)}(?![\p{{L}}\p{{N}}])", IntentOptions);

    public bool MatchesRevision(TicketPurchase previous, PurchaseReply kind) => kind switch
    {
        PurchaseReply.ChangeDate => Date != previous.Date && SameStation(From, previous.From) && SameStation(To, previous.To),
        PurchaseReply.ChangeOrigin => Date == previous.Date && !SameStation(From, previous.From) && SameStation(To, previous.To),
        PurchaseReply.ChangeDestination => Date == previous.Date && SameStation(From, previous.From) && !SameStation(To, previous.To),
        PurchaseReply.Change => !Equals(previous),
        _ => false
    };

    public static bool MentionsDate(string? input) =>
        input is not null && (DatePattern.IsMatch(input) || UnresolvedDatePattern.IsMatch(input));

    public static DateOnly? ReadExplicitDate(string input)
    {
        var matches = DatePattern.Matches(input);
        if (matches.Count != 1 || ParseDates(input) is not [var date])
            return null;

        var match = matches[0];
        var prefix = input[..match.Index];
        var weekday = Regex.Match(prefix, $@"\b(?<day>{Weekdays}),?\s+$", IntentOptions);
        if (weekday.Success)
        {
            prefix = prefix[..weekday.Index];
            if (ReadWeekday(weekday.Groups["day"].Value) != date.DayOfWeek ||
                WeekdayModifier.IsMatch(prefix))
                return null;
        }

        return UnresolvedDatePattern.IsMatch(prefix) ||
            UnresolvedDatePattern.IsMatch(input[(match.Index + match.Length)..]) ||
            Regex.IsMatch(prefix, @"\b\d{1,2}\s+(?:of|or|en|and|tot|to)\s+$", IntentOptions)
            ? null : date;
    }

    public IEnumerable<(string Stated, string Selected)> StationAliases(string input, PurchaseReply? revisionKind,
        StationSelection[]? selections) =>
        StatedStations(TimeWindow.WithoutExpressions(input), revisionKind)
            .Where(station => !SameStation(NormalizeStation(station.Stated), NormalizeStation(station.Selected)) &&
                FindStationSelection(NormalizeStation(station.Stated), selections) is null);

    private IEnumerable<(string Stated, string Selected)> StatedStations(string routeText, PurchaseReply? revisionKind)
    {
        var route = MatchRoute(routeText);
        if (route.Success)
        {
            yield return (route.Groups["from"].Value.Trim(), From);
            yield return (route.Groups["to"].Value.Trim(), To);
            yield break;
        }

        if (revisionKind is PurchaseReply.ChangeOrigin or PurchaseReply.ChangeDestination &&
            ReadReplacementStation(routeText, revisionKind.Value) is { } station)
            yield return (station, revisionKind == PurchaseReply.ChangeOrigin ? From : To);
    }

    public static string? ReadReplacementStation(string input, PurchaseReply kind)
    {
        var routeText = TimeWindow.WithoutExpressions(input);
        var route = MatchRoute(routeText);
        var origin = kind == PurchaseReply.ChangeOrigin;
        var side = origin ? "vanuit|van|from" : "naar|to";
        var station = route.Success
            ? route.Groups[origin ? "from" : "to"].Value
            : Regex.Match(routeText,
                $@"\b(?:{side})\s+(?<station>.+?)(?=\s+(?:in plaats|instead|als|as)\b|{RouteEnd})",
                IntentOptions).Groups["station"].Value;
        return SpecifiedStation(station);
    }

    public static string? BareReplacementStationRequest(string input, PurchaseReply kind)
    {
        var name = input.TrimEnd('.', '!').TrimEnd();
        if (!Regex.IsMatch(name, @"\A\p{L}[\p{L}\p{M}\d '’\-]*\z", IntentOptions) ||
            SpecifiedStation(name) is not { } station || IsBareAffirmation(name))
            return null;

        return kind switch
        {
            PurchaseReply.ChangeOrigin => $"Vanuit {station}",
            PurchaseReply.ChangeDestination => $"Naar {station}",
            _ => null
        };
    }

    private static string? SpecifiedStation(string input)
    {
        var name = Regex.Replace(input.Trim(), @"\s+(?:graag|alstublieft|please)$", "", IntentOptions);
        return name.Length == 0 || Regex.IsMatch(name,
            @"\A(?:een|an?|another|ander(?:e)?|different|het|the|iets|something)\b|\A(?:(?:vertrek|aankomst)?station)$",
            IntentOptions) ? null : name;
    }

    private static bool SameStation(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(left, right);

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

    private const string Weekdays =
        "maandag|dinsdag|woensdag|donderdag|vrijdag|zaterdag|zondag|monday|tuesday|wednesday|thursday|friday|saturday|sunday";
    private const string RouteEnd =
        @"(?=\s+(?:op|on|voor|for|na|after|vanaf|tot|om|at|tegen|by|rond|around|" + Weekdays + @")\b|[,.!?;]|\s*$)";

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
        Weekdays + @")\b",
        IntentOptions);

    private static readonly string[] DutchWeekdays =
        ["zondag", "maandag", "dinsdag", "woensdag", "donderdag", "vrijdag", "zaterdag"];

    private const string DateUnits = "dag(?:en)?|week|weken|maand(?:en)?|jaar|jaren|days?|weeks?|months?|years?";
    private static readonly Regex WeekdayModifier = new(
        $@"\b(?:(?:volgende|komende|aanstaande|vorige|deze|next|this|last|coming|elke|every)\s+|(?:{DateUnits})(?:\s+(?:later|erna|daarna|geleden|after|ago|from now))?(?:\s+(?:op|on))?\s+)$",
        IntentOptions);

    private static readonly Regex WeekdaySuffix = new(
        $@"^\s*,?\s*(?:(?:of|or|later|erna|daarna|volgende|next)\b|(?:in|over)\s+(?:[\p{{L}}\d]+\s+)*(?:{DateUnits})\b|van\s+(?:de\s+)?(?:deze|volgende|komende|aanstaande|vorige)\s+(?:{DateUnits})\b|(?:[\p{{L}}\d]+\s+){{0,3}}(?:{DateUnits})\s+(?:later|erna|daarna|geleden|after|ago|from now)\b)",
        IntentOptions);

    public static bool HasModifiedWeekday(string input) =>
        UnresolvedDatePattern.Matches(input).Any(match => ReadWeekday(match.Value) is not null &&
            (WeekdayModifier.IsMatch(input[..match.Index]) || WeekdaySuffix.IsMatch(input[(match.Index + match.Length)..])));

    public static DateOnly? ResolvePlainWeekday(string input, DateOnly today)
    {
        var dates = UnresolvedDatePattern.Matches(input);
        if (DatePattern.IsMatch(input) || dates.Count != 1)
            return null;

        if (HasModifiedWeekday(input))
            return null;

        return ReadWeekday(dates[0].Value) is { } weekday
            ? today.AddDays(((int)weekday - (int)today.DayOfWeek + 7) % 7)
            : null;
    }

    private static DayOfWeek? ReadWeekday(string value)
    {
        var weekday = Array.IndexOf(DutchWeekdays, value.ToLowerInvariant());
        return weekday >= 0 ? (DayOfWeek)weekday :
            Enum.TryParse<DayOfWeek>(value, ignoreCase: true, out var englishDay) ? englishDay : null;
    }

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

    public static bool StationMatches(string stated, string actual, StationSelection[]? selections = null)
    {
        var expected = NormalizeStation(stated);
        var selected = FindStationSelection(expected, selections);
        if (selected is not null)
            return StringComparer.OrdinalIgnoreCase.Equals(selected.Name, actual);

        var actualName = NormalizeStation(actual);
        return string.Equals(actualName, expected, StringComparison.OrdinalIgnoreCase) ||
               actualName.StartsWith(expected + " ", StringComparison.OrdinalIgnoreCase);
    }

    private static StationSelection? FindStationSelection(string normalizedQuery, StationSelection[]? selections) =>
        selections?.LastOrDefault(selection => SameStation(NormalizeStation(selection.Query), normalizedQuery));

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

    private static readonly Regex PurchaseInstruction = new(
        @"\A(?:koop[ \t]+(?:(?:een|dit|dat|het)[ \t]+)?(?:dag)?ticket|buy[ \t]+(?:(?:a|this|that|the)[ \t]+)?(?:day[ \t]+)?ticket)\b",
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

    public static bool IsBareAffirmation(string input) => Regex.IsMatch(input,
        @"\A(?:ja|ja hoor|jazeker|zeker|ok|oké|prima|doe maar|yes|yep|yeah|sure|okay)[.!?]*\z", IntentOptions);

    public static bool StartsPurchaseInstruction(string input) => PurchaseInstruction.IsMatch(input);

    public static bool LooksLikePurchaseRequest(string input) => Regex.IsMatch(input,
        @"\b(?:dagtickets?|tickets?)\b", IntentOptions) &&
        Regex.IsMatch(input, @"\b(?:koop|kopen|aankopen|bestel|buy|purchase)\b", IntentOptions);

    public static bool IsReferencedPurchaseInstruction(string input) => Regex.IsMatch(input,
        @"\A(?:koop\s+(?:dit|dat|het)\s+(?:dag)?ticket|buy\s+(?:this|that|the)\s+(?:day\s+)?ticket)[.!]?\z", IntentOptions);
    public static bool HasStatedRoute(string input) => MatchRoute(input).Success;
    public static string WithoutDates(string input) => DatePattern.Replace(input, " ");

    // shortcut: handles a small command grammar; other wording requires a separate confirmation.
    public bool IsPurchaseCommand(string input)
    {
        if (input.EndsWith('.') || input.EndsWith('!'))
            input = input[..^1].TrimEnd();
        if (input.Contains('\n') || input.Contains('\r') ||
            PurchaseInstruction.Match(input) is not { Success: true } instruction)
            return false;

        var details = TimeWindow.TrimTrailingExpressions(input)[instruction.Length..].TrimStart();
        if (details.Equals("voor vroeger", StringComparison.OrdinalIgnoreCase))
            return true;

        var route = MatchRoute(details);
        if (route.Success && route.Index == 0)
            details = details[route.Length..].TrimStart();

        if (details.Length == 0)
            return true;

        var datePrefix = Regex.Match(details, @"\A(?:op|on|voor|for)\s+", IntentOptions);
        return datePrefix.Success && DatePattern.Match(details, datePrefix.Length) is { Success: true } date &&
               date.Index == datePrefix.Length && date.Index + date.Length == details.Length &&
               ParseDates(details) is [var travelDate] && travelDate == Date;
    }
}
