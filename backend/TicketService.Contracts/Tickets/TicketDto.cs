namespace TicketService.Contracts.Tickets;

public record TicketDto(Guid Id, string From, string To, DateOnly Date, long Revision);
