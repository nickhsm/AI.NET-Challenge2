namespace TicketService.Domain.Entities;

public class Platform
{
    public int Id { get; set; }
    public required string GtfsStopId { get; set; }
    public int StationId { get; set; }
    public string? Code { get; set; }
}
