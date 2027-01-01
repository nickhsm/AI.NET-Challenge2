using TicketService.Domain.Entities;
using TicketService.Infrastructure.Models;

namespace TicketService.Infrastructure.Repositories;

public interface ITimetableRepository
{
    Task<IReadOnlyList<Station>> SearchStationsAsync(string query, CancellationToken cancellationToken = default);

    Task<StationDetailsResult?> FindStationDetailsAsync(
        string stationName,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JourneyResult>> FindJourneysAsync(
        string from,
        string to,
        DateOnly date,
        TimeSpan? departAfter = null,
        TimeSpan? departBefore = null,
        TimeSpan? arriveAfter = null,
        TimeSpan? arriveBefore = null,
        CancellationToken cancellationToken = default,
        bool requireSameDayDeparture = false);
}
