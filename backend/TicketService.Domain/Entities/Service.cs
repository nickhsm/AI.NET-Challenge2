namespace TicketService.Domain.Entities;

public class Service
{
    public int Id { get; set; }
    public required string GtfsServiceId { get; set; }
}
