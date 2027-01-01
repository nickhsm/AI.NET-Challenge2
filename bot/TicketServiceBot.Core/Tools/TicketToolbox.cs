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
    internal const string Failed = "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.";

    internal static (string Text, string? Card, int? NextOffset, ChangeTicket[] Displayed) Page(
        AccountGuard.ToolResult result, int offset, bool textOnly, string? intro = null)
    {
        string WithIntro(string text) => intro is null ? text : $"{intro}\n{text}";

        if (!result.IsSuccess)
            return (WithIntro(Failed), null, null, []);
        try
        {
            var tickets = JsonSerializer.Deserialize<Ticket[]>(result.Payload, JsonSerializerOptions.Web);
            if (tickets is null || tickets.Any(ticket => ticket is null || ticket.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(ticket.From) || string.IsNullOrWhiteSpace(ticket.To) || ticket.Date is null))
                return (WithIntro(Failed), null, null, []);
            if (tickets.Length == 0)
                return (WithIntro("Je hebt geen tickets."), null, null, []);
            var ordered = tickets.OrderBy(ticket => ticket.Date).ThenBy(ticket => ticket.Id).ToArray();
            if (offset >= ordered.Length)
                return ("Er zijn geen volgende tickets.", null, null, []);
            var lines = new List<string> { WithIntro("Je tickets:") };
            var index = offset;
            while (index < ordered.Length && index < offset + 10)
            {
                var ticket = ordered[index];
                var row = $"- Ticket {index + 1}: {ticket.Id}: {ticket.From} → {ticket.To} op {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";
                var remaining = ordered.Length - index - 1;
                var suffix = remaining > 0 ? "\n" + RemainingTickets(remaining) : "";
                var candidate = string.Join("\n", lines.Append(row)) + suffix;
                var card = ListCard(ordered.AsSpan(offset, index - offset + 1), remaining, offset, intro);
                if (index == offset && !textOnly && candidate.Length <= JourneyCardBuilder.MaxResponseLength &&
                    card.Length > JourneyCardBuilder.MaxResponseLength)
                    return (candidate, null, remaining > 0 ? index + 1 : null,
                        [new ChangeTicket(ticket.Id, ticket.From!, ticket.To!, ticket.Date!.Value, ticket.Revision)]);
                if (candidate.Length > JourneyCardBuilder.MaxResponseLength ||
                    (!textOnly && card.Length > JourneyCardBuilder.MaxResponseLength))
                    break;
                lines.Add(row);
                index++;
            }
            if (index == offset)
            {
                const string tooLarge = "Dit ticket is te groot om te tonen. Neem contact op met de ticketdienst.";
                return index + 1 < ordered.Length
                    ? (WithIntro($"{tooLarge} Ticket-ID: {ordered[index].Id}. {RemainingTickets(ordered.Length - index - 1)}"), null, index + 1, [])
                    : (WithIntro(tooLarge), null, null, []);
            }
            if (index < ordered.Length)
                lines.Add(RemainingTickets(ordered.Length - index));
            return (string.Join("\n", lines), ListCard(ordered.AsSpan(offset, index - offset), ordered.Length - index, offset, intro),
                index < ordered.Length ? index : null,
                ordered.Skip(offset).Take(index - offset).Select(t => new ChangeTicket(t.Id, t.From!, t.To!, t.Date!.Value, t.Revision)).ToArray());
        }
        catch (JsonException)
        {
            return (WithIntro(Failed), null, null, []);
        }
    }

    private static string RemainingTickets(int count) =>
        $"{count} tickets over. Typ 'volgende tickets' voor de volgende pagina.";

    private static string ListCard(ReadOnlySpan<Ticket> tickets, int remaining, int offset, string? intro)
    {
        var body = new List<object>
        {
            new { type = "TextBlock", text = "Je tickets", size = "Large", weight = "Bolder", wrap = true }
        };
        if (intro is not null)
            body.Insert(0, new { type = "TextBlock", text = intro, wrap = true });
        for (var index = 0; index < tickets.Length; index++)
        {
            var ticket = tickets[index];
            body.Add(new { type = "TextBlock", text = $"Ticket {offset + index + 1}", weight = "Bolder", separator = true, wrap = true });
            body.Add(new { type = "TextBlock", text = $"Ticket-ID: {ticket.Id}", spacing = "small", wrap = true });
            body.Add(new { type = "TextBlock", text = $"{ticket.From} → {ticket.To}", spacing = "small", wrap = true });
            body.Add(new { type = "TextBlock", text = $"Reisdatum: {ticket.Date!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}", spacing = "small", wrap = true });
        }
        if (remaining > 0)
            body.Add(new { type = "TextBlock", text = RemainingTickets(remaining), wrap = true });
        return SerializeCard(body);
    }

    internal static string ProposalCard(string from, string to, DateOnly date, string times)
    {
        var body = new List<object>
        {
            new { type = "TextBlock", text = "Er is geen ticket gekocht.", wrap = true },
            new { type = "TextBlock", text = "Dagticket", size = "Large", weight = "Bolder", separator = true, wrap = true },
            new { type = "TextBlock", text = $"{from} → {to}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"Reisdatum: {date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}", spacing = "small", wrap = true }
        };
        if (times.Length > 0)
            body.Add(new { type = "TextBlock", text = times[2..], spacing = "small", wrap = true });
        body.Add(new { type = "TextBlock", text = "Wil je dit dagticket kopen?", separator = true, wrap = true });
        return SerializeCard(body);
    }

    internal static string ReceiptCard(string id, string from, string to, DateOnly date) =>
        SerializeCard(new object[]
        {
            new { type = "TextBlock", text = "Aankoopbewijs", size = "Large", weight = "Bolder", wrap = true },
            new { type = "TextBlock", text = "Dagticket", weight = "Bolder", separator = true, wrap = true },
            new { type = "TextBlock", text = $"Ticket-ID: {id}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"{from} → {to}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"Reisdatum: {date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}", spacing = "small", wrap = true }
        });

    internal static string ChangeConfirmationCard(ChangeTicket ticket, DateOnly newDate) =>
        SerializeCard(new object[]
        {
            new { type = "TextBlock", text = "Ticket wijzigen", size = "Large", weight = "Bolder", wrap = true },
            new { type = "TextBlock", text = "Dagticket", weight = "Bolder", separator = true, wrap = true },
            new { type = "TextBlock", text = $"Ticket-ID: {ticket.Id}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"{ticket.From} → {ticket.To}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"Huidige reisdatum: {ticket.Date:yyyy-MM-dd}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"Nieuwe reisdatum: {newDate:yyyy-MM-dd}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = "Bevestigen? (ja/nee)", separator = true, wrap = true }
        });

    internal static string ChangedTicketCard(ChangeTicket ticket) =>
        SerializeCard(new object[]
        {
            new { type = "TextBlock", text = "Ticket gewijzigd", size = "Large", weight = "Bolder", wrap = true },
            new { type = "TextBlock", text = "Dagticket", weight = "Bolder", separator = true, wrap = true },
            new { type = "TextBlock", text = $"Ticket-ID: {ticket.Id}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"{ticket.From} → {ticket.To}", spacing = "small", wrap = true },
            new { type = "TextBlock", text = $"Reisdatum: {ticket.Date:yyyy-MM-dd}", spacing = "small", wrap = true }
        });

    internal static string Card(string text)
    {
        var body = text.Split('\n').Select((line, index) => new
        {
            type = "TextBlock", text = line, wrap = true, separator = index > 0
        }).ToArray();
        return SerializeCard(body);
    }

    private static string SerializeCard(object body) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.0",
            ["body"] = body
        });

    private sealed record Ticket(Guid Id, string? From, string? To, DateOnly? Date, long? Revision);
}
