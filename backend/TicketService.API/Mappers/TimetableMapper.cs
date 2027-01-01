using TicketService.API.StationPhotos;
using TicketService.Contracts.Timetable;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.Models;

namespace TicketService.API.Mappers;

public static class TimetableMapper
{
    public static StationDto ToStationDto(this Station station) => new(station.NameNl);

    public static StationDetailsDto ToStationDetailsDto(
        this StationDetailsResult details,
        StationPhotoCatalog photos) => new(
        details.Station.NameNl,
        photos.FindOrPlaceholder(details.Station.GtfsStopId),
        details.Departures.Select(item => new StationDepartureDto(item.Departure, item.TrainNumber, item.Destination)).ToList(),
        details.HasMoreDepartures,
        details.EstimatedNeighbours,
        details.DepartureCoverage.ToString().ToLowerInvariant());

    public static JourneyDto ToJourneyDto(this JourneyResult journey, StationPhotoCatalog photos) => new(
        journey.Date,
        journey.Changes,
        journey.Legs.Select(leg => leg.ToLegDto()).ToList(),
        photos.Find(journey.DepartureStationId),
        photos.Find(journey.ArrivalStationId));

    public static LegDto ToLegDto(this LegResult leg) => new(
        leg.From,
        leg.To,
        leg.TrainNumber,
        leg.Departure,
        leg.Arrival,
        leg.StationNames,
        leg.IsBus,
        leg.IntermediateArrivalTimes,
        leg.GtfsTripId,
        leg.ServiceDate,
        leg.BoardingStopSequence,
        leg.AlightingStopSequence);
}
