namespace TicketService.Contracts.Timetable;

// Date is the service date: every leg belongs to it, even when it arrives after midnight.
public record JourneyDto(
    DateOnly Date,
    int Changes,
    IReadOnlyList<LegDto> Legs,
    StationPhotoDto? DeparturePhoto = null,
    StationPhotoDto? ArrivalPhoto = null);
