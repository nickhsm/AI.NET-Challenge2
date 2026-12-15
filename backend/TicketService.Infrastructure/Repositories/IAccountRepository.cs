using TicketService.Domain.Entities;

namespace TicketService.Infrastructure.Repositories;

public interface IAccountRepository
{
    Task<Account> LoginAsync(string email, CancellationToken cancellationToken = default);

    Task<Account?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
