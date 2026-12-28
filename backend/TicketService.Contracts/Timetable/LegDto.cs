namespace TicketService.Contracts.Timetable;

public record LegDto(string From, string To, string TrainNumber, DateTime Departure, DateTime Arrival,
    IReadOnlyList<string> StationNames, bool IsBus, IReadOnlyList<DateTime> IntermediateArrivalTimes,
    string GtfsTripId, DateOnly ServiceDate, int BoardingStopSequence, int AlightingStopSequence);
