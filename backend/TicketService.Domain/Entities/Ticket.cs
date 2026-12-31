namespace TicketService.Domain.Entities;

public class Ticket
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid OperationId { get; set; }
    public required string From { get; set; }
    public required string To { get; set; }
    public DateOnly Date { get; set; }
    public long Revision { get; set; }
    public DateOnly? PurchaseDate { get; set; }
    public string? PurchaseTimeBounds { get; set; }
}
