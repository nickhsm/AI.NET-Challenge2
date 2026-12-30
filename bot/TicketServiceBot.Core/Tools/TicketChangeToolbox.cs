using System.Net.Http.Json;
using System.Text.Json;

namespace TicketServiceBot.Core.Tools;

internal sealed record ChangeTicket(Guid Id, string From, string To, DateOnly Date);
internal sealed record TicketChangeState(Guid AccountId, ChangeTicket[] Tickets, DateOnly NewDate,
    ChangeTicket? Selected = null, bool AwaitingDate = false);

public sealed class TicketChangeToolbox
{
    internal const string ListTool = "changeTicketList";
    internal const string SaveTool = "changeTicketSave";
    private readonly AccountGuard _guard;

    public TicketChangeToolbox(AccountGuard guard)
    {
        _guard = guard;
        guard.RegisterAccountTool(ListTool, _ => new HttpRequestMessage(HttpMethod.Get, "api/tickets"));
        guard.RegisterAccountTool(SaveTool, args => new HttpRequestMessage(HttpMethod.Patch,
            $"api/tickets/{args.GetProperty("id").GetGuid()}")
        {
            Content = JsonContent.Create(args)
        });
    }

    public async Task<string> StartChange(string from, string to, string newDate)
    {
        var session = _guard.Session;
        session.TicketChange = null;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) ||
            !DateOnly.TryParseExact(newDate, "yyyy-MM-dd", out var date))
            return session.TicketChangeReply = "Please provide both Stations and the new date (yyyy-MM-dd).";
        var arguments = JsonSerializer.SerializeToElement(new { from, to, newDate });
        try
        {
            var result = await _guard.CallAsync(ListTool, arguments);
            if (session.AwaitingEmail)
                return AgentChatService.LoginPrompt;
            return session.TicketChangeReply = Begin(session, result, from, to, date);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return session.TicketChangeReply = "The ticket service is unavailable. Please try again later.";
        }
    }

    internal static string Begin(ChatSession session, AccountGuard.ToolResult result, string from, string to,
        DateOnly date)
    {
        try
        {
            var tickets = result.IsSuccess
                ? JsonSerializer.Deserialize<ChangeTicket[]>(result.Payload, JsonSerializerOptions.Web)
                : null;
            if (tickets is null || tickets.Any(t => t is null || t.Id == Guid.Empty || t.From is null || t.To is null))
                return "Your tickets could not be retrieved.";
            var matching = tickets.Where(t => t.From.Equals(from.Trim(), StringComparison.OrdinalIgnoreCase) &&
                                               t.To.Equals(to.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length == 0)
                return "No Tickets match those Stations. Please provide more information.";
            session.TicketChange = new TicketChangeState(session.AccountId!.Value, matching, date);
            return "Select a Ticket by number:\n" + string.Join("\n", matching.Select((ticket, index) =>
                $"{index + 1}. {ticket.Id}: {ticket.From} → {ticket.To} on {ticket.Date:yyyy-MM-dd}"));
        }
        catch (JsonException)
        {
            return "Your tickets could not be retrieved.";
        }
    }

    internal static async Task<string> HandleAsync(ChatSession session, AccountGuard guard, string input)
    {
        var change = session.TicketChange!;
        if (session.AccountId != change.AccountId)
        {
            session.TicketChange = null;
            return "The Account changed. Please start again.";
        }
        if (change.AwaitingDate)
        {
            if (!DateOnly.TryParseExact(input, "yyyy-MM-dd", out var date))
                return "Please provide another date as yyyy-MM-dd.";
            if (date == change.Selected!.Date)
                return "The Ticket already has that date. Please provide another date.";
            change = change with { NewDate = date, AwaitingDate = false };
            session.TicketChange = change;
            return $"Ticket {change.Selected.Id}: {change.Selected.From} → {change.Selected.To}, {change.Selected.Date:yyyy-MM-dd} → {date:yyyy-MM-dd}. Confirm? (yes/no)";
        }
        if (change.Selected is null)
        {
            if (!int.TryParse(input, out var number) || number < 1 || number > change.Tickets.Length)
                return "Please select a Ticket by number.";
            var selected = change.Tickets[number - 1];
            if (selected.Date == change.NewDate)
            {
                session.TicketChange = null;
                return "The Ticket already has that date. No change is needed.";
            }
            session.TicketChange = change with { Selected = selected };
            return $"Ticket {selected.Id}: {selected.From} → {selected.To}, {selected.Date:yyyy-MM-dd} → {change.NewDate:yyyy-MM-dd}. Confirm? (yes/no)";
        }
        if (input.Equals("no", StringComparison.OrdinalIgnoreCase) || input.Equals("nee", StringComparison.OrdinalIgnoreCase))
        {
            session.TicketChange = change with { AwaitingDate = true };
            return "No change was made. Please provide another date as yyyy-MM-dd.";
        }
        if (!input.Equals("yes", StringComparison.OrdinalIgnoreCase) && !input.Equals("ja", StringComparison.OrdinalIgnoreCase))
            return "Please answer yes or no.";
        session.TicketChange = null;
        var ticket = change.Selected;
        var args = JsonSerializer.SerializeToElement(new
        {
            id = ticket.Id, originalDate = ticket.Date, newDate = change.NewDate
        });
        try
        {
            using var _ = guard.UseSession(session);
            var result = await guard.CallAsync(SaveTool, args);
            // A rejected Account must never cause this confirmed change to resume after login.
            if (session.AwaitingEmail)
                session.PendingAction = null;
            if (result.StatusCode is null || (int)result.StatusCode >= 500 ||
                result.StatusCode == System.Net.HttpStatusCode.RequestTimeout)
                return "The outcome is unknown. List your Tickets to check the current date before trying again.";
            if (!result.IsSuccess)
                return "The Ticket or Timetable may have changed. No confirmed change was made; please start again.";
            var updated = JsonSerializer.Deserialize<ChangeTicket>(result.Payload, JsonSerializerOptions.Web);
            if (updated is null || updated.Id != ticket.Id || updated.From != ticket.From ||
                updated.To != ticket.To || updated.Date != change.NewDate)
                return "The outcome is unknown. List your Tickets to check the current date before trying again.";
            return $"Updated Ticket {updated.Id}: {updated.From} → {updated.To} on {updated.Date:yyyy-MM-dd}.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "The outcome is unknown. List your Tickets to check the current date before trying again.";
        }
    }
}
