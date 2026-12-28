namespace TicketService.Contracts.Timetable;

// Date is the requested search date, not the GTFS service date; a leg may arrive after midnight.
public record JourneyDto(
    DateOnly Date,
    int Changes,
    IReadOnlyList<LegDto> Legs,
    StationPhotoDto? DeparturePhoto = null,
    StationPhotoDto? ArrivalPhoto = null);
