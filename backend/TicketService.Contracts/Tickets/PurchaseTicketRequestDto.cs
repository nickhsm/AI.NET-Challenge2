namespace TicketService.Contracts.Tickets;

public record PurchaseTicketRequestDto(
    string? From,
    string? To,
    DateOnly? Date,
    string? DepartAfter = null,
    string? DepartBefore = null,
    string? ArriveAfter = null,
    string? ArriveBefore = null,
    Guid? OperationId = null);
