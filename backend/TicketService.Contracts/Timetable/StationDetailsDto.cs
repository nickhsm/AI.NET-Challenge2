namespace TicketService.Contracts.Timetable;

public record StationDetailsDto(
    string Name,
    StationPhotoDto Photo,
    IReadOnlyList<StationDepartureDto> Departures,
    bool HasMoreDepartures,
    IReadOnlyList<string> EstimatedNeighbours);

public record StationDepartureDto(DateTime Departure, string TrainNumber, string Destination);
