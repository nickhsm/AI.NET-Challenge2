using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Exceptions;

namespace TicketService.Infrastructure.Repositories;

public class TicketRepository(TicketServiceDbContext db, ITimetableRepository timetable) : ITicketRepository
{
    public async Task<IReadOnlyList<Ticket>> ListAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.Tickets.AsNoTracking().Where(ticket => ticket.AccountId == accountId)
            .OrderBy(ticket => ticket.Date).ThenBy(ticket => ticket.Id).ToListAsync(cancellationToken);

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
        // Parsed times are compared at second precision; null on a stored ticket means its original bounds are unknown.
        var timeBounds = FormattableString.Invariant(
            $"{departAfter?.Ticks}/{departBefore?.Ticks}/{arriveAfter?.Ticks}/{arriveBefore?.Ticks}");

        Ticket Replay(Ticket previous) =>
            previous.From.Equals(from, StringComparison.OrdinalIgnoreCase) &&
            previous.To.Equals(to, StringComparison.OrdinalIgnoreCase) &&
            previous.Date == date &&
            previous.PurchaseTimeBounds == timeBounds
                ? previous
                : throw new TicketOperationConflictException();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var existing = await db.Tickets.AsNoTracking()
            .SingleOrDefaultAsync(t => t.AccountId == accountId && t.OperationId == operationId, cancellationToken);
        if (existing is not null) return Replay(existing);

        // The reseed truncates StopTimes first; hold a read lock so it can't change the timetable during purchase.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"StopTimes\" IN ACCESS SHARE MODE", cancellationToken);
        var journeys = await timetable.FindJourneysAsync(
            from, to, date, departAfter, departBefore, arriveAfter, arriveBefore, cancellationToken,
            requireSameDayDeparture: true);
        if (journeys.Count == 0) return null;

        var legs = journeys[0].Legs;
        var ticket = new Ticket
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            OperationId = operationId,
            From = legs[0].From,
            To = legs[^1].To,
            Date = date,
            PurchaseTimeBounds = timeBounds
        };
        db.Tickets.Add(ticket);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_Tickets_AccountId_OperationId"
        })
        {
            await transaction.RollbackAsync(cancellationToken);
            db.Entry(ticket).State = EntityState.Detached;
            var winner = await db.Tickets.AsNoTracking()
                .SingleAsync(t => t.AccountId == accountId && t.OperationId == operationId, cancellationToken);
            return Replay(winner);
        }

        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }
}
