using TicketService.Domain.Entities;

namespace TicketService.Infrastructure.Repositories;

public interface ITicketRepository
{
    Task<IReadOnlyList<Ticket>> ListAsync(Guid accountId, CancellationToken cancellationToken);

    Task<Ticket?> ChangeDateAsync(Guid accountId, Guid ticketId, DateOnly originalDate, DateOnly newDate, long revision,
        CancellationToken cancellationToken);

    Task<Ticket?> PurchaseAsync(
        Guid accountId,
        string from,
        string to,
        DateOnly date,
        Guid operationId,
        TimeSpan? departAfter,
        TimeSpan? departBefore,
        TimeSpan? arriveAfter,
        TimeSpan? arriveBefore,
        CancellationToken cancellationToken);
}
