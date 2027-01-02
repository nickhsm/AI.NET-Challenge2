using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TicketServiceBot.Core.AdaptiveCardBuilders;
using TicketServiceBot.Core.Conversation;

namespace TicketServiceBot.Core.Tools;

internal sealed record ChangeTicket(Guid Id, string From, string To, DateOnly Date, long? Revision);
internal sealed record TicketChangeState(Guid AccountId, ChangeTicket[] Tickets, DateOnly NewDate,
    ChangeTicket? Selected = null, bool AwaitingDate = false, DateOnly? FilterDate = null,
    int PageStart = 0, int DisplayedCount = 0, bool ListedReference = false);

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

    public async Task<string> ChangeListedTicket(int number, string? newDate = null)
    {
        var session = _guard.Session;
        session.TicketChange = null;
        if (session.AccountId is not { } account || session.TicketListAccount != account ||
            !session.TicketReferences.TryGetValue(number, out var shown) || shown.Revision is null or < 0)
        {
            session.TicketChangeReply = "Kies een getoond ticket uit je laatste ticketlijst. Vraag je tickets zo nodig opnieuw op.";
            return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
        }
        if (!string.IsNullOrWhiteSpace(newDate) && !DateOnly.TryParseExact(newDate, "yyyy-MM-dd", out _))
        {
            session.TicketChangeReply = "Geef de nieuwe datum op als yyyy-MM-dd.";
            return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
        }
        try
        {
            var valid = await IsCurrentAsync(session, _guard, account, shown);
            if (session.AwaitingEmail)
            {
                session.PendingAction = null;
                session.TicketChangeReply = AgentChatService.LoginPrompt;
                return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
            }
            if (!valid)
            {
                session.TicketReferences.Clear();
                session.TicketChangeReply = "Het ticket kon niet worden bevestigd of is gewijzigd. Vraag je tickets opnieuw op.";
                return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
            }
            if (string.IsNullOrWhiteSpace(newDate))
            {
                session.TicketChange = new TicketChangeState(account, [shown], default, shown, AwaitingDate: true, ListedReference: true);
                session.TicketChangeReply = "Geef de nieuwe datum op als yyyy-MM-dd.";
            }
            else
            {
                var date = DateOnly.ParseExact(newDate, "yyyy-MM-dd");
                if (date == shown.Date)
                    session.TicketChangeReply = "Het ticket heeft al deze datum. Wijzigen is niet nodig.";
                else
                {
                    session.TicketChange = new TicketChangeState(account, [shown], date, shown, ListedReference: true);
                    session.TicketChangeReply = Confirmation(shown, date);
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            session.TicketChangeReply = "Het ticket kon niet worden bevestigd. Vraag je tickets opnieuw op.";
        }
        return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
    }

    private static async Task<bool> IsCurrentAsync(ChatSession session, AccountGuard guard, Guid account, ChangeTicket shown)
    {
        using var _ = guard.UseSession(session);
        var result = await guard.CallAsync(ListTool, JsonSerializer.SerializeToElement(new { }));
        var tickets = result.IsSuccess
            ? JsonSerializer.Deserialize<ChangeTicket[]>(result.Payload, JsonSerializerOptions.Web) : null;
        var matches = tickets?.Where(t => t is not null && t.Id == shown.Id).ToArray();
        return session.AccountId == account && matches is { Length: 1 } && matches[0] == shown;
    }

    public async Task<string> StartChange(string from, string to, string newDate)
    {
        var session = _guard.Session;
        session.TicketChange = null;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) ||
            !DateOnly.TryParseExact(newDate, "yyyy-MM-dd", out var date))
            return session.TicketChangeReply = "Geef beide stations en de nieuwe datum op (yyyy-MM-dd).";
        var arguments = JsonSerializer.SerializeToElement(new { from, to, newDate });
        try
        {
            var result = await _guard.CallAsync(ListTool, arguments);
            if (session.SignInRequired)
                return AgentChatService.LoginPrompt;
            session.TicketChangeReply = Begin(session, result, from, to, date);
            return "De toepassing toont de opties voor de ticketwijziging afzonderlijk.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            session.TicketChangeReply = "De ticketdienst is momenteel niet bereikbaar. Probeer het later opnieuw.";
            return "De toepassing toont het resultaat van de ticketwijziging afzonderlijk.";
        }
    }

    internal static string Begin(ChatSession session, AccountGuard.ToolResult result, string from, string to,
        DateOnly date)
    {
        if ((int?)result.StatusCode is >= 500 ||
            result.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
            return TicketToolbox.Failed;

        try
        {
            var tickets = result.IsSuccess
                ? JsonSerializer.Deserialize<ChangeTicket[]>(result.Payload, JsonSerializerOptions.Web)
                : null;
            if (tickets is null || tickets.Any(t => t is null || t.Id == Guid.Empty || t.From is null || t.To is null || t.Revision is null or < 0))
                return "Je tickets konden niet worden opgehaald.";

            var matching = tickets.Where(t => t.From.Equals(from.Trim(), StringComparison.OrdinalIgnoreCase) &&
                                               t.To.Equals(to.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length == 0)
                return "Geen tickets gevonden voor deze stations. Geef meer informatie op.";
            session.TicketChange = new TicketChangeState(session.AccountId!.Value, matching, date);
            return RenderSelection(session, null, 0);
        }
        catch (JsonException)
        {
            return "Je tickets konden niet worden opgehaald.";
        }
    }

    private static string RenderSelection(ChatSession session, DateOnly? filterDate, int pageStart)
    {
        var change = session.TicketChange!;
        var tickets = filterDate is { } date
            ? change.Tickets.Where(ticket => ticket.Date == date).ToArray()
            : change.Tickets;
        var output = new StringBuilder("Kies een ticket op nummer:");
        var rows = tickets.Skip(pageStart).Select((ticket, index) =>
        {
            var row = $"\n{pageStart + index + 1}. {ticket.Id}: {ticket.From} → {ticket.To} op {ticket.Date:yyyy-MM-dd}";
            return row.Length <= JourneyCardBuilder.MaxResponseLength - 512
                ? row : $"\n{pageStart + index + 1}. {ticket.Id}: op {ticket.Date:yyyy-MM-dd}";
        }).ToArray();
        if (output.Length + rows.Sum(row => (long)row.Length) <= JourneyCardBuilder.MaxResponseLength)
        {
            foreach (var row in rows)
                output.Append(row);
            session.TicketChange = change with { FilterDate = filterDate, PageStart = pageStart, DisplayedCount = rows.Length };
            return output.ToString();
        }

        var shown = 0;
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            var omitted = rows.Length - index - 1;
            var suffix = omitted > 0 ? $"\n{omitted} tickets niet getoond. Typ volgende voor de volgende pagina of geef de huidige datum op als yyyy-MM-dd." : "";
            if ((long)output.Length + row.Length + suffix.Length > JourneyCardBuilder.MaxResponseLength)
                break;
            output.Append(row);
            shown++;
        }

        if (shown < rows.Length)
            output.Append($"\n{rows.Length - shown} tickets niet getoond. Typ volgende voor de volgende pagina of geef de huidige datum op als yyyy-MM-dd.");
        session.TicketChange = change with { FilterDate = filterDate, PageStart = pageStart, DisplayedCount = shown };
        return output.ToString();
    }

    internal static async Task<string> HandleAsync(ChatSession session, AccountGuard guard, string input)
    {
        var change = session.TicketChange!;
        if (session.AccountId != change.AccountId)
        {
            session.TicketChange = null;
            return "Het account is gewijzigd. Begin opnieuw.";
        }

        if (change.AwaitingDate)
        {
            if (!DateOnly.TryParseExact(input, "yyyy-MM-dd", out var date))
                return "Geef een andere datum op als yyyy-MM-dd.";
            if (change.ListedReference)
            {
                try
                {
                    if (!await IsCurrentAsync(session, guard, change.AccountId, change.Selected!))
                    {
                        session.PendingAction = null;
                        session.TicketChange = null;
                        session.TicketReferences.Clear();
                        return session.AwaitingEmail ? AgentChatService.LoginPrompt :
                            "Het ticket kon niet worden bevestigd of is gewijzigd. Vraag je tickets opnieuw op.";
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
                {
                    session.TicketChange = null;
                    return "Het ticket kon niet worden bevestigd. Vraag je tickets opnieuw op.";
                }
            }
            if (date == change.Selected!.Date)
                return "Het ticket heeft al deze datum. Geef een andere datum op.";
            change = change with { NewDate = date, AwaitingDate = false };
            session.TicketChange = change;
            return Confirmation(change.Selected, date);
        }

        if (change.Selected is null)
        {
            if (DateOnly.TryParseExact(input, "yyyy-MM-dd", out var currentDate))
            {
                var filtered = change.Tickets.Where(ticket => ticket.Date == currentDate).ToArray();
                return filtered.Length == 0 ? "Geen tickets gevonden voor die huidige datum." : RenderSelection(session, currentDate, 0);
            }

            var currentTickets = change.FilterDate is { } filter
                ? change.Tickets.Where(ticket => ticket.Date == filter).ToArray()
                : change.Tickets;
            if (input.Equals("volgende", StringComparison.OrdinalIgnoreCase))
            {
                var next = change.PageStart + change.DisplayedCount;
                return next < currentTickets.Length
                    ? RenderSelection(session, change.FilterDate, next)
                    : "Er is geen volgende pagina. Typ eerste voor de eerste pagina of geef een huidige datum op.";
            }
            if (input.Equals("eerste", StringComparison.OrdinalIgnoreCase))
                return RenderSelection(session, change.FilterDate, 0);

            if (!int.TryParse(input, out var number) || number <= change.PageStart || number > change.PageStart + change.DisplayedCount)
                return "Kies een getoond ticket op nummer, typ volgende of eerste, of geef de huidige datum op als yyyy-MM-dd.";
            var selected = currentTickets[number - 1];
            if (selected.Date == change.NewDate)
            {
                session.TicketChange = null;
                return "Het ticket heeft al deze datum. Wijzigen is niet nodig.";
            }
            session.TicketChange = change with { Selected = selected };
            return Confirmation(selected, change.NewDate);
        }

        if (input.Equals("no", StringComparison.OrdinalIgnoreCase) || input.Equals("nee", StringComparison.OrdinalIgnoreCase))
        {
            session.TicketChange = change with { AwaitingDate = true };
            return "Er is niets gewijzigd. Geef een andere datum op als yyyy-MM-dd.";
        }
        if (!input.Equals("yes", StringComparison.OrdinalIgnoreCase) && !input.Equals("ja", StringComparison.OrdinalIgnoreCase))
            return "Antwoord met ja of nee.";

        session.TicketChange = null;
        var ticket = change.Selected;
        var args = JsonSerializer.SerializeToElement(new
        {
            id = ticket.Id, originalDate = ticket.Date, newDate = change.NewDate, revision = ticket.Revision
        });
        try
        {
            using var _ = guard.UseSession(session);
            var result = await guard.CallAsync(SaveTool, args);
            // A rejected Account must never cause this confirmed change to resume after login.
            if (session.SignInRequired)
            {
                session.PendingAction = null;
                return AgentChatService.LoginPrompt;
            }

            if (result.StatusCode is null || (int)result.StatusCode >= 500 ||
                result.StatusCode == HttpStatusCode.RequestTimeout)
                return "De uitkomst is onbekend. Vraag je tickets op om de huidige datum te controleren voordat je het opnieuw probeert.";
            if (!result.IsSuccess)
                return "Het ticket of de dienstregeling is mogelijk gewijzigd. Er is geen wijziging bevestigd; begin opnieuw.";
            var updated = JsonSerializer.Deserialize<ChangeTicket>(result.Payload, JsonSerializerOptions.Web);
            if (updated is null || updated.Id != ticket.Id || updated.From != ticket.From ||
                updated.To != ticket.To || updated.Date != change.NewDate || updated.Revision != ticket.Revision + 1)
                return "De uitkomst is onbekend. Vraag je tickets op om de huidige datum te controleren voordat je het opnieuw probeert.";
            var card = TicketToolbox.ChangedTicketCard(updated);
            return card.Length <= JourneyCardBuilder.MaxResponseLength
                ? card
                : $"Ticket gewijzigd: {updated.Id}, {updated.From} → {updated.To} op {updated.Date:yyyy-MM-dd}.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "De uitkomst is onbekend. Vraag je tickets op om de huidige datum te controleren voordat je het opnieuw probeert.";
        }
    }

    private static string Confirmation(ChangeTicket ticket, DateOnly newDate)
    {
        var card = TicketToolbox.ChangeConfirmationCard(ticket, newDate);
        return card.Length <= JourneyCardBuilder.MaxResponseLength
            ? card
            : $"Ticket {ticket.Id}: {ticket.From} → {ticket.To}, {ticket.Date:yyyy-MM-dd} → {newDate:yyyy-MM-dd}. Bevestigen? (ja/nee)";
    }
}
