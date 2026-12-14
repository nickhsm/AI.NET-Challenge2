namespace TicketService.Contracts.Timetable;

public record JourneysDto(int Total, IReadOnlyList<JourneyDto> Journeys);
