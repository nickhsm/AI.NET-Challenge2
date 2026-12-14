using TicketService.Contracts.Timetable;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.Models;

namespace TicketService.API.Mappers;

public static class TimetableMapper
{
    public static StationDto ToDto(this Station station) => new(station.NameNl);

    public static JourneyDto ToDto(this JourneyResult journey) => new(
        journey.Date,
        journey.Changes,
        journey.Legs.Select(leg => new LegDto(leg.From, leg.To, leg.TrainNumber, leg.Departure, leg.Arrival)).ToList());
}
