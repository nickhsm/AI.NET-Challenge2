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

    public bool HasTimeWindow => DepartAfter is not null || DepartBefore is not null ||
        ArriveAfter is not null || ArriveBefore is not null;

    public bool SameRouteAndDate(TicketPurchase other) => Date == other.Date &&
        StringComparer.OrdinalIgnoreCase.Equals(From, other.From) &&
        StringComparer.OrdinalIgnoreCase.Equals(To, other.To);

    // True when every journey matching this purchase also falls inside the requested window.
    public bool IsWithin(TicketPurchase window) =>
        LowerBoundSatisfied(DepartAfter, window.DepartAfter) &&
        UpperBoundSatisfied(DepartBefore, window.DepartBefore) &&
        LowerBoundSatisfied(ArriveAfter, window.ArriveAfter) &&
        UpperBoundSatisfied(ArriveBefore, window.ArriveBefore);

    private static bool LowerBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseMinutes(actual, out var a) && TryParseMinutes(required, out var r) && a >= r);

    private static bool UpperBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseMinutes(actual, out var a) && TryParseMinutes(required, out var r) && a <= r);

    private static bool TryParseMinutes(string? value, out int minutes)
    {
        minutes = 0;
        var parts = value?.Split(':');
        if (parts is not { Length: 2 } ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
            hours is < 0 or > 46 || mins is < 0 or > 59)
            return false;
        minutes = hours * 60 + mins;
        return true;
    }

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

    // shortcut: recognize simple imperatives, not general intent; use a structured purchase action if broader phrasing is needed.
    public static bool IsExplicitRequest(string input) =>
        Regex.IsMatch(input, @"\A(?:koop\s+(?:(?:een|dit|dat|het)\s+)?(?:dag)?ticket|buy\s+(?:(?:a|this|that|the)\s+)?(?:day\s+)?ticket)\b", IntentOptions) &&
        !Regex.IsMatch(input, @"[?,;\r\n]|[.!]\s+|\b(?:niet|geen|nooit|niets|zonder|tenzij|als|eerst|bekijk|toon|vergelijk|wacht|annuleer|grapje|zodra|wanneer|nadat|bevestig\w*|goedkeur\w*|not|never|no|without|unless|if|first|show|browse|compare|wait|cancel|kidding|don['’]t|once|when(?:ever)?|confirm\w*|approv\w*)\b", IntentOptions);
}
