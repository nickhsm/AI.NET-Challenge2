namespace TicketService.Infrastructure.Exceptions;

public class InvalidEmailException(string email)
    : Exception($"Invalid email address '{email}'.");
