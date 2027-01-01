namespace TicketService.Contracts.Timetable;

public record StationDetailsDto(
    string Name,
    StationPhotoDto Photo,
    IReadOnlyList<StationDepartureDto> Departures,
    bool HasMoreDepartures,
    IReadOnlyList<string> EstimatedNeighbours,
    string DepartureCoverage);

public record StationDepartureDto(DateTime Departure, string TrainNumber, string Destination);
