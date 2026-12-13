namespace TicketService.Domain.Entities;

public class StopTime
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int PlatformId { get; set; }
    public int StopSequence { get; set; }
    public TimeSpan ArrivalTime { get; set; }
    public TimeSpan DepartureTime { get; set; }
    public short PickupType { get; set; }
    public short DropOffType { get; set; }
}
