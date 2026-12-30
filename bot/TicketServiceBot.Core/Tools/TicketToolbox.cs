using System.Globalization;
using System.Text.Json;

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

    public async Task<string> ListTickets(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _guard.CallAsync(ToolName, JsonSerializer.SerializeToElement(new { }), cancellationToken);
            return result.StatusCode is null ? result.Body : FormatResult(result);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return "De ticketdienst is momenteel niet bereikbaar. Probeer het later opnieuw.";
        }
    }

    internal static string FormatResult(AccountGuard.ToolResult result)
    {
        if (!result.IsSuccess)
            return "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";
        try
        {
            var tickets = JsonSerializer.Deserialize<Ticket[]>(result.Payload, JsonSerializerOptions.Web);
            if (tickets is null || tickets.Any(ticket => ticket is null || ticket.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(ticket.From) || string.IsNullOrWhiteSpace(ticket.To) || ticket.Date is null))
                return "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";
            if (tickets.Length == 0)
                return "Je hebt geen tickets.";
            return "Je tickets:\n" + string.Join("\n", tickets.Select(ticket =>
                $"- {ticket.Id}: {ticket.From} → {ticket.To} op {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}"));
        }
        catch (JsonException)
        {
            return "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";
        }
    }

    private sealed record Ticket(Guid Id, string? From, string? To, DateOnly? Date);
}
