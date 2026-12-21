using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

internal sealed record TicketPurchase(string From, string To, DateOnly Date)
{
    public const string ToolName = "buyTicket";
    public const string OptInPrompt = "Er is geen ticket gekocht. Begin je aankoopverzoek met ‘Koop een dagticket’ of ‘Buy a day ticket’.";
    private const string MissingReceipt = "De ticketdienst bevestigde de aankoop, maar stuurde geen bruikbaar aankoopbewijs. Koop het ticket niet opnieuw zonder dit te controleren.";
    private const string UnknownOutcome = "De ticketdienst kon de aankoop niet bevestigen. Het ticket is mogelijk wel gekocht; koop het niet opnieuw zonder dit te controleren.";
    private const string FailedPurchase = "Het ticket is niet gekocht. De ticketdienst heeft de aankoop geweigerd.";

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

    public bool Equals(TicketPurchase? other) => other is not null && Date == other.Date &&
        StringComparer.OrdinalIgnoreCase.Equals(From, other.From) &&
        StringComparer.OrdinalIgnoreCase.Equals(To, other.To);

    public override int GetHashCode() => HashCode.Combine(Date,
        StringComparer.OrdinalIgnoreCase.GetHashCode(From), StringComparer.OrdinalIgnoreCase.GetHashCode(To));

    private const RegexOptions IntentOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // shortcut: recognize simple imperatives, not general intent; use a structured purchase action if broader phrasing is needed.
    public static bool IsExplicitRequest(string input) =>
        Regex.IsMatch(input, @"\A(?:koop\s+(?:(?:een|dit|dat|het)\s+)?(?:dag)?ticket|buy\s+(?:(?:a|this|that|the)\s+)?(?:day\s+)?ticket)\b", IntentOptions) &&
        !Regex.IsMatch(input, @"[?,;\r\n]|[.!]\s+|\b(?:niet|geen|nooit|niets|zonder|tenzij|als|eerst|bekijk|toon|vergelijk|wacht|annuleer|grapje|not|never|no|without|unless|if|first|show|browse|compare|wait|cancel|kidding|don['’]t)\b", IntentOptions);
}
