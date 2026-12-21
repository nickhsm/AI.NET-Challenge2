namespace TicketService.Contracts.Tickets;

public record PurchaseTicketRequestDto(string? From, string? To, DateOnly? Date);
