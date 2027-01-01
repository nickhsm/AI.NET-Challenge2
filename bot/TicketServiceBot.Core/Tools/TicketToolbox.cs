using System.Globalization;
using System.Text;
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
    internal const string Failed = "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";

    internal static string FormatResult(AccountGuard.ToolResult result, int? maxLength = JourneyCardBuilder.MaxResponseLength)
    {
        if (!result.IsSuccess)
            return Failed;
        try
        {
            var tickets = JsonSerializer.Deserialize<Ticket[]>(result.Payload, JsonSerializerOptions.Web);
            if (tickets is null || tickets.Any(ticket => ticket is null || ticket.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(ticket.From) || string.IsNullOrWhiteSpace(ticket.To) || ticket.Date is null))
                return Failed;
            if (tickets.Length == 0)
                return "Je hebt geen tickets.";
            var rows = tickets.Select(ticket =>
                $"- {ticket.Id}: {ticket.From} → {ticket.To} op {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}").ToArray();
            var fullLength = "Je tickets:".Length + rows.Sum(row => (long)row.Length + 1);
            if (maxLength is null || fullLength <= maxLength)
                return "Je tickets:\n" + string.Join("\n", rows);

            var output = new StringBuilder("Je tickets:");
            var allOmitted = $"\n{rows.Length} tickets niet getoond.";
            if (output.Length + allOmitted.Length > maxLength)
                return "";
            for (var index = 0; index < rows.Length; index++)
            {
                var remaining = rows.Length - index - 1;
                var suffix = remaining == 0 ? "" : $"\n{remaining} tickets niet getoond.";
                if ((long)output.Length + 1 + rows[index].Length + suffix.Length > maxLength)
                    return output.Append($"\n{rows.Length - index} tickets niet getoond.").ToString();
                output.Append('\n').Append(rows[index]);
            }
            return output.ToString();
        }
        catch (JsonException)
        {
            return Failed;
        }
    }

    private sealed record Ticket(Guid Id, string? From, string? To, DateOnly? Date);
}
