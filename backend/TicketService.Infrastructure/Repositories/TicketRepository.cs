using Microsoft.EntityFrameworkCore;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;

namespace TicketService.Infrastructure.Repositories;

public class TicketRepository(TicketServiceDbContext db, ITimetableRepository timetable) : ITicketRepository
{
    public async Task<Ticket?> PurchaseAsync(Guid accountId, string from, string to, DateOnly date, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The reseed truncates StopTimes first; hold a read lock so it can't change the timetable during purchase.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"StopTimes\" IN ACCESS SHARE MODE", cancellationToken);
        var journeys = await timetable.FindJourneysAsync(from, to, date, cancellationToken: cancellationToken);
        if (journeys.Count == 0) return null;

        var legs = journeys[0].Legs;
        var ticket = new Ticket
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            From = legs[0].From,
            To = legs[^1].To,
            Date = date
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }
}
