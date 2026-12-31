namespace TicketService.Contracts.Tickets;

public sealed record ChangeTicketRequestDto(DateOnly? OriginalDate, DateOnly? NewDate, long? Revision);
