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
            return Unavailable;
        }
    }

    internal const string Unavailable = "The ticket service is currently unavailable. Please try again later.";
    private const string Failed = "Your tickets could not be retrieved. Please try again later.";

    internal static string FormatResult(AccountGuard.ToolResult result)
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
                return "You have no tickets.";
            return "Your tickets:\n" + string.Join("\n", tickets.Select(ticket =>
                $"- {ticket.Id}: {ticket.From} → {ticket.To} on {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}"));
        }
        catch (JsonException)
        {
            return Failed;
        }
    }

    private sealed record Ticket(Guid Id, string? From, string? To, DateOnly? Date);
}
