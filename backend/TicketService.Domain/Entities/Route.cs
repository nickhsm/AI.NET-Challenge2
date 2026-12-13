namespace TicketService.Domain.Entities;

public class Route
{
    public int Id { get; set; }
    public required string GtfsRouteId { get; set; }
    public required string ShortName { get; set; }
    public required string LongName { get; set; }
    public int Type { get; set; }
}
