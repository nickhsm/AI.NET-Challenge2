namespace TicketService.Infrastructure.Exceptions;

public sealed class TicketOperationConflictException()
    : Exception("This operation ID is already associated with a purchase whose parameters do not match or cannot be verified.");
