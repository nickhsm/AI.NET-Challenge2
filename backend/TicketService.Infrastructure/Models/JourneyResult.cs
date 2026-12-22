namespace TicketService.Infrastructure.Models;

public record LegResult(string From, string To, string TrainNumber, DateTime Departure, DateTime Arrival,
    IReadOnlyList<string> StationNames, bool IsBus, string GtfsTripId, DateOnly ServiceDate,
    int BoardingStopSequence, int AlightingStopSequence);

// Date is the service date; a leg may arrive on the next calendar day.
public record JourneyResult(
    DateOnly Date,
    int Changes,
    IReadOnlyList<LegResult> Legs,
    string DepartureStationId,
    string ArrivalStationId);
