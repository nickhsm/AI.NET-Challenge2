using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;

namespace TicketService.Infrastructure.Repositories;

public class TicketRepository(TicketServiceDbContext db, ITimetableRepository timetable) : ITicketRepository
{
    public async Task<Ticket?> PurchaseAsync(
        Guid accountId,
        string from,
        string to,
        DateOnly date,
        Guid operationId,
        TimeSpan? departAfter,
        TimeSpan? departBefore,
        TimeSpan? arriveAfter,
        TimeSpan? arriveBefore,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var existing = await db.Tickets.AsNoTracking()
            .SingleOrDefaultAsync(t => t.AccountId == accountId && t.OperationId == operationId, cancellationToken);
        if (existing is not null) return existing;

        // The reseed truncates StopTimes first; hold a read lock so it can't change the timetable during purchase.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"StopTimes\" IN ACCESS SHARE MODE", cancellationToken);
        var journeys = await timetable.FindJourneysAsync(
            from, to, date, departAfter, departBefore, arriveAfter, arriveBefore, cancellationToken);
        if (journeys.Count == 0) return null;

        var legs = journeys[0].Legs;
        var ticket = new Ticket
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            OperationId = operationId,
            From = legs[0].From,
            To = legs[^1].To,
            Date = date
        };
        db.Tickets.Add(ticket);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            db.Entry(ticket).State = EntityState.Detached;
            return await db.Tickets.AsNoTracking()
                .SingleAsync(t => t.AccountId == accountId && t.OperationId == operationId, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }
}
