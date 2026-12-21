namespace TicketService.Infrastructure.Exceptions;

public class GtfsSeedConflictException(string message, Exception innerException) : Exception(message, innerException);
