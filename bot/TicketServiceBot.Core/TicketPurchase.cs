namespace TicketServiceBot.Core;

internal sealed record TicketPurchase(string From, string To, DateOnly Date)
{
    public const string ToolName = "buyTicket";
}
