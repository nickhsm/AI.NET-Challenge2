using TicketService.Domain.Entities;

namespace TicketService.Infrastructure.Models;

public record StationDetailsResult(
    Station Station,
    IReadOnlyList<StationDepartureResult> Departures,
    bool HasMoreDepartures,
    IReadOnlyList<string> EstimatedNeighbours,
    DepartureCoverage DepartureCoverage);

public record StationDepartureResult(DateTime Departure, string TrainNumber, string Destination);

public enum DepartureCoverage { Unavailable, Partial, Full }
