namespace TicketService.Domain.Entities;

public class Transfer
{
    public int FromPlatformId { get; set; }
    public int ToPlatformId { get; set; }
    public TimeSpan MinTransferTime { get; set; }
}
