namespace TicketService.Domain.Entities;

public class Trip
{
    public int Id { get; set; }
    public required string GtfsTripId { get; set; }
    public int RouteId { get; set; }
    public int ServiceId { get; set; }
    public required string TrainNumber { get; set; }
    public required string Headsign { get; set; }
}
