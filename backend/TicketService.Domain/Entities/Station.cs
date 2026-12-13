namespace TicketService.Domain.Entities;

public class Station
{
    public int Id { get; set; }
    public required string GtfsStopId { get; set; }
    public required string NameNl { get; set; }
    public required string NameFr { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public TimeSpan MinChangeTime { get; set; }
}
