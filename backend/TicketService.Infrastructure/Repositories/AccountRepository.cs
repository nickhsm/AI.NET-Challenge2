using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Exceptions;

namespace TicketService.Infrastructure.Repositories;

public class AccountRepository(TicketServiceDbContext db) : IAccountRepository
{
    public async Task<Account> LoginAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        if (!IsValidEmail(normalized)) throw new InvalidEmailException(email);

        var existing = await db.Accounts.FirstOrDefaultAsync(account => account.Email == normalized, cancellationToken);
        if (existing is not null) return existing;

        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            Email = normalized,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return account;
        }
        // Two chats can create an account with the same email at once; the loser returns the winner's account.
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(account).State = EntityState.Detached;
            return await db.Accounts.SingleAsync(a => a.Email == normalized, cancellationToken);
        }
    }

    public async Task<Account?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Accounts.AsNoTracking().FirstOrDefaultAsync(account => account.Id == id, cancellationToken);

    // Spec: local@domain.tld, no whitespace, exactly one @, non-empty local part, domain containing a dot.
    private static bool IsValidEmail(string email)
    {
        if (email.Length > 254 || email.Any(char.IsWhiteSpace)) return false;

        var at = email.IndexOf('@');
        if (at <= 0 || email.IndexOf('@', at + 1) >= 0) return false;

        var domain = email[(at + 1)..];
        var dot = domain.IndexOf('.');
        return dot > 0 && dot < domain.Length - 1;
    }
}
