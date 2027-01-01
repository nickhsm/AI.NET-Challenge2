using System.Globalization;
using System.Text.Json;
using TicketServiceBot.Core.AdaptiveCardBuilders;

namespace TicketServiceBot.Core.Tools;

public sealed class TicketToolbox
{
    public const string ToolName = "listTickets";
    private readonly AccountGuard _guard;

    public TicketToolbox(AccountGuard guard)
    {
        _guard = guard;
        guard.RegisterAccountTool(ToolName, _ => new HttpRequestMessage(HttpMethod.Get, "api/tickets"));
    }

    public string ListTickets()
    {
        _guard.RequestTicketList();
        return "De ticketlijst wordt afzonderlijk opgehaald en getoond.";
    }

    internal const string Unavailable = "De ticketdienst is momenteel niet bereikbaar. Probeer het later opnieuw.";
    private const string Failed = "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";

    internal static (string Text, int? NextOffset) Page(AccountGuard.ToolResult result, int offset, bool textOnly)
    {
        if (!result.IsSuccess)
            return (Failed, null);
        try
        {
            var tickets = JsonSerializer.Deserialize<Ticket[]>(result.Payload, JsonSerializerOptions.Web);
            if (tickets is null || tickets.Any(ticket => ticket is null || ticket.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(ticket.From) || string.IsNullOrWhiteSpace(ticket.To) || ticket.Date is null))
                return (Failed, null);
            if (tickets.Length == 0)
                return ("Je hebt geen tickets.", null);
            var ordered = tickets.OrderBy(ticket => ticket.Date).ThenBy(ticket => ticket.Id).ToArray();
            if (offset >= ordered.Length)
                return ("Er zijn geen volgende tickets.", null);
            var lines = new List<string> { "Je tickets:" };
            var index = offset;
            while (index < ordered.Length && index < offset + 10)
            {
                var ticket = ordered[index];
                var row = $"- {ticket.Id}: {ticket.From} → {ticket.To} op {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";
                var remaining = ordered.Length - index - 1;
                var suffix = remaining > 0 ? "\n" + RemainingTickets(remaining) : "";
                var candidate = string.Join("\n", lines.Append(row)) + suffix;
                if (candidate.Length > JourneyCardBuilder.MaxResponseLength ||
                    (!textOnly && AsCard(candidate).Length > JourneyCardBuilder.MaxResponseLength))
                    break;
                lines.Add(row);
                index++;
            }
            if (index == offset)
            {
                const string tooLarge = "Dit ticket is te groot om te tonen. Neem contact op met de ticketdienst.";
                return index + 1 < ordered.Length
                    ? ($"{tooLarge} Ticket-ID: {ordered[index].Id}. {RemainingTickets(ordered.Length - index - 1)}", index + 1)
                    : (tooLarge, null);
            }
            if (index < ordered.Length)
                lines.Add(RemainingTickets(ordered.Length - index));
            return (string.Join("\n", lines), index < ordered.Length ? index : null);
        }
        catch (JsonException)
        {
            return (Failed, null);
        }
    }

    private static string RemainingTickets(int count) =>
        $"{count} tickets over. Typ 'volgende tickets' voor de volgende pagina.";

    internal static string AsCard(string text)
    {
        if (!text.StartsWith("Je tickets:\n", StringComparison.Ordinal))
            return text;
        return Card(text);
    }

    internal static string Card(string text)
    {
        var body = text.Split('\n').Select((line, index) => new
        {
            type = "TextBlock", text = line, wrap = true, separator = index > 0
        }).ToArray();
        var card = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.0",
            ["body"] = body
        });
        return card;
    }

    private sealed record Ticket(Guid Id, string? From, string? To, DateOnly? Date);
}
