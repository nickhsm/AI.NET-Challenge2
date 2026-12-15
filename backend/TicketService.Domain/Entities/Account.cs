namespace TicketService.Domain.Entities;

public class Account
{
    public Guid Id { get; set; }
    public required string Email { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
