using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Models;

namespace TicketService.Infrastructure.Repositories;

public class TimetableRepository(TicketServiceDbContext db) : ITimetableRepository
{
    private const int StationMatchCount = 10;
    private const int SuggestionCount = 5;
    private const int MaxLegs = 5;
    private const int GtfsBusRouteType = 3;
    private const int GtfsRailReplacementBusRouteType = 714;

    // Nobody waits longer than this at one station while changing trains.
    private static readonly TimeSpan MaxChangeWait = TimeSpan.FromHours(2);

    public async Task<IReadOnlyList<Station>> SearchStationsAsync(string query, CancellationToken cancellationToken = default)
    {
        var stations = await db.Stations.AsNoTracking().ToListAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(query))
            return stations.OrderBy(s => s.NameNl).Take(StationMatchCount).ToList();

        query = query.Trim().Normalize();
        var exactMatches = stations
            .Where(station => string.Equals(station.NameNl.Normalize(), query, StringComparison.OrdinalIgnoreCase))
            .Take(StationMatchCount)
            .ToList();
        if (exactMatches.Count > 0)
            return exactMatches;

        return stations
            .Select(station => (station, score: Score(station.NameNl, query)))
            .Where(match => match.score > 0)
            .OrderByDescending(match => match.score)
            .ThenBy(match => match.station.NameNl)
            .Take(StationMatchCount)
            .Select(match => match.station)
            .ToList();
    }

    public async Task<IReadOnlyList<JourneyResult>> FindJourneysAsync(
        string from,
        string to,
        DateOnly date,
        TimeSpan? departAfter = null,
        TimeSpan? departBefore = null,
        TimeSpan? arriveAfter = null,
        TimeSpan? arriveBefore = null,
        CancellationToken cancellationToken = default,
        bool requireSameDayDeparture = false)
    {
        var stations = await db.Stations.AsNoTracking().ToListAsync(cancellationToken);
        var byName = stations.ToDictionary(station => station.NameNl, StringComparer.OrdinalIgnoreCase);

        var first = await db.ServiceDates.MinAsync(serviceDate => (DateOnly?)serviceDate.Date, cancellationToken);
        var last = await db.ServiceDates.MaxAsync(serviceDate => (DateOnly?)serviceDate.Date, cancellationToken);
        if (first is null || last is null) throw new TimetableEmptyException();

        // The last service date's trips may run past midnight into the next calendar day.
        var afterLastServiceDate = date.DayNumber == last.Value.DayNumber + 1
            ? await LoadDayAsync(date, stations, cancellationToken)
            : null;
        if ((date < first || date > last) &&
            (afterLastServiceDate is null || afterLastServiceDate.Departures.Count == 0))
            throw new OutsideTimetableCoverageException(date, first.Value, last.Value);

        var fromStation = byName.TryGetValue(from, out var foundFrom) ? foundFrom : throw Suggest(from, stations);
        var toStation = byName.TryGetValue(to, out var foundTo) ? foundTo : throw Suggest(to, stations);
        if (fromStation.Id == toStation.Id)
        {
            if (afterLastServiceDate is not null)
                throw new OutsideTimetableCoverageException(date, first.Value, last.Value);
            return [];
        }

        var day = afterLastServiceDate ?? await LoadDayAsync(date, stations, cancellationToken);
        var filters = new Filters(departAfter, departBefore, arriveAfter, arriveBefore, requireSameDayDeparture);

        // Only widen the search when nothing shallower matches, except when a departure time is
        // given: then keep connections that leave before the earliest journey found so far.
        var journeys = new List<JourneyResult>();
        DateTime? earliestDeparture = null;
        for (var legs = 1; legs <= MaxLegs; legs++)
        {
            var legFilters = filters;
            if (earliestDeparture is { } cutoff)
            {
                var limit = cutoff - date.ToDateTime(TimeOnly.MinValue);
                legFilters = filters with { StrictBefore = limit };
            }

            var found = FindWithLegs(day, fromStation, toStation, date, legs, legFilters)
                .Where(journey => journey.Changes == legs - 1)
                .ToList();
            if (journeys.Count == 0)
            {
                if (found.Count == 0) continue;
                journeys.AddRange(found);
                if (departAfter is null) break;
                earliestDeparture = found.Min(journey => journey.Legs[0].Departure);
                continue;
            }

            journeys.AddRange(found.Where(journey => journey.Legs[0].Departure < earliestDeparture));
        }

        if (afterLastServiceDate is not null && journeys.Count == 0)
            throw new OutsideTimetableCoverageException(date, first.Value, last.Value);

        return journeys
            .OrderBy(journey => journey.Legs[0].Departure)
            .ThenBy(journey => journey.Legs[^1].Arrival)
            .ToList();
    }

    private static UnknownStationException Suggest(string name, List<Station> stations) =>
        new(name, stations
            .Select(station => (station.NameNl, score: Score(station.NameNl, name)))
            .Where(match => match.score > 0)
            .OrderByDescending(match => match.score)
            .Take(SuggestionCount)
            .Select(match => match.NameNl)
            .ToList());

    private async Task<Day> LoadDayAsync(DateOnly date, List<Station> stations, CancellationToken cancellationToken)
    {
        // The feed keeps late-night trips on their service date, so yesterday's 25:22 is today's 01:22 train.
        var serviceDates = await db.ServiceDates
            .Where(serviceDate => serviceDate.Date == date || serviceDate.Date == date.AddDays(-1))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var serviceIds = serviceDates.Select(serviceDate => serviceDate.ServiceId).Distinct().ToList();
        var occurrences = serviceDates
            .GroupBy(serviceDate => serviceDate.ServiceId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(serviceDate => (
                        ServiceDate: serviceDate.Date,
                        Offset: serviceDate.Date == date ? TimeSpan.Zero : TimeSpan.FromHours(-24)))
                    .ToList());

        var rows = await (from stopTime in db.StopTimes
                          join trip in db.Trips on stopTime.TripId equals trip.Id
                          join route in db.Routes on trip.RouteId equals route.Id
                          join platform in db.Platforms on stopTime.PlatformId equals platform.Id
                          where serviceIds.Contains(trip.ServiceId)
                          select new
                          {
                              trip.GtfsTripId,
                              trip.ServiceId,
                              trip.TrainNumber,
                              IsBus = route.Type == GtfsBusRouteType || route.Type == GtfsRailReplacementBusRouteType,
                              platform.StationId,
                              stopTime.StopSequence,
                              stopTime.ArrivalTime,
                              stopTime.DepartureTime,
                              stopTime.PickupType,
                              stopTime.DropOffType
                          }).AsNoTracking().ToListAsync(cancellationToken);

        var calls = rows
            .SelectMany(row => occurrences[row.ServiceId].Select(occurrence =>
            {
                var offset = occurrence.Offset;
                return new Call(
                    new TripOccurrence(row.GtfsTripId, occurrence.ServiceDate),
                    row.TrainNumber,
                    row.IsBus,
                    row.StationId,
                    row.StopSequence,
                    row.ArrivalTime + offset,
                    row.DepartureTime + offset,
                    row.PickupType == 0,
                    row.DropOffType == 0);
            }))
            .Where(call => call.Arrival >= TimeSpan.Zero || call.Departure >= TimeSpan.Zero)
            .ToList();

        return new Day(
            calls.GroupBy(call => call.Trip).ToDictionary(group => group.Key, group => group.OrderBy(call => call.StopSequence).ToList()),
            calls.Where(call => call.Pickup).GroupBy(call => call.StationId).ToDictionary(group => group.Key, group => group.OrderBy(call => call.Departure).ToList()),
            stations.ToDictionary(station => station.Id, station => station.NameNl),
            stations.ToDictionary(station => station.Id, station => station.MinChangeTime));
    }

    private static List<JourneyResult> FindWithLegs(Day day, Station from, Station to, DateOnly date, int legs, Filters filters)
    {
        var journeys = new List<JourneyResult>();
        if (!day.Departures.TryGetValue(from.Id, out var boardings)) return journeys;

        foreach (var boarding in boardings)
        {
            if (filters.RequireSameDayDeparture &&
                (boarding.Departure < TimeSpan.Zero || boarding.Departure >= TimeSpan.FromDays(1))) continue;
            if (filters.DepartAfter is { } departAfter && boarding.Departure < departAfter) continue;
            // Equal bounds explicitly request an exact departure; other upper bounds are exclusive.
            if (filters.DepartBefore is { } departBefore &&
                (boarding.Departure > departBefore ||
                 (boarding.Departure == departBefore && filters.DepartAfter != departBefore))) continue;
            if (filters.StrictBefore is { } strictBefore && boarding.Departure >= strictBefore) continue;

            Explore(day, boarding, from, to, date, legs, filters, [], [], journeys);
        }

        return journeys;
    }

    private static void Explore(
        Day day,
        Call boarding,
        Station from,
        Station to,
        DateOnly date,
        int legsLeft,
        Filters filters,
        HashSet<(TripOccurrence Trip, int StopSequence, int LegsLeft)> expanded,
        List<PendingLeg> legs,
        List<JourneyResult> journeys)
    {
        if (!day.Trips.TryGetValue(boarding.Trip, out var trip)) return;
        var boardIndex = trip.FindIndex(call => call.StopSequence == boarding.StopSequence);
        if (boardIndex < 0) return;

        // Riding the same train again in the same search only repeats its onward options.
        // shortcut: a journey that rejoins this train by different earlier legs is not reported, add suffix replay if that matters.
        if (!expanded.Add((boarding.Trip, boarding.StopSequence, legsLeft))) return;

        for (var index = boardIndex + 1; index < trip.Count; index++)
        {
            var call = trip[index];
            if (!call.DropOff) continue;
            if (filters.ArriveBefore is { } arriveBefore && call.Arrival > arriveBefore) break;

            var reachesDestination = call.StationId == to.Id;
            var canChange =
                !reachesDestination &&
                legsLeft > 1 &&
                call.StationId != from.Id;
            if (!reachesDestination && !canChange) continue;

            legs.Add(new PendingLeg(
                trip,
                boardIndex,
                index,
                boarding,
                call));

            if (reachesDestination &&
                (filters.ArriveAfter is not { } arriveAfter || call.Arrival >= arriveAfter))
            {
                journeys.Add(new JourneyResult(date, legs.Count - 1,
                    legs.Select(leg => Materialize(day, date, leg)).ToList(), from.GtfsStopId, to.GtfsStopId));
            }

            if (canChange && day.Departures.TryGetValue(call.StationId, out var nextDepartures))
            {
                var earliest = call.Arrival + day.ChangeTimes[call.StationId];
                foreach (var departure in nextDepartures)
                {
                    if (departure.Departure < earliest) continue;
                    if (departure.Departure > earliest + MaxChangeWait) break;
                    Explore(day, departure, from, to, date, legsLeft - 1, filters, expanded, legs, journeys);
                }
            }

            legs.RemoveAt(legs.Count - 1);
        }
    }

    private static LegResult Materialize(Day day, DateOnly date, PendingLeg leg) => new(
        day.Names[leg.Boarding.StationId],
        day.Names[leg.Alighting.StationId],
        leg.Alighting.TrainNumber,
        At(date, leg.Boarding.Departure),
        At(date, leg.Alighting.Arrival),
        leg.Trip.Skip(leg.BoardIndex).Take(leg.Index - leg.BoardIndex + 1)
            .Select(stop => day.Names[stop.StationId]).ToArray(),
        leg.Alighting.IsBus,
        leg.Trip.Skip(leg.BoardIndex + 1).Take(leg.Index - leg.BoardIndex - 1)
            .Select(stop => At(date, stop.Arrival)).ToArray(),
        leg.Boarding.Trip.GtfsTripId,
        leg.Boarding.Trip.ServiceDate,
        leg.Boarding.StopSequence,
        leg.Alighting.StopSequence);

    private static DateTime At(DateOnly date, TimeSpan time) => date.ToDateTime(TimeOnly.MinValue).Add(time);

    // Orders station names the way a fuzzy finder would: matching characters in order,
    // rewarded for a prefix and for staying together. Returns 0 when the query does not match.
    internal static int Score(string text, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;

        var haystack = Fold(text);
        var score = 0;
        var position = 0;
        var run = 0;
        foreach (var character in Fold(query))
        {
            if (char.IsWhiteSpace(character)) continue;
            var found = haystack.IndexOf(character, position);
            if (found < 0) return 0;

            score += 20 - Math.Min(19, found - position);
            run = found == position ? run + 1 : 0;
            score += found == 0 ? 10 : 0;
            score += run * 3;
            position = found + 1;
        }

        return score;
    }

    private static string Fold(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.ToLowerInvariant(character));
        return folded.ToString();
    }

    private readonly record struct TripOccurrence(string GtfsTripId, DateOnly ServiceDate);

    private readonly record struct PendingLeg(
        List<Call> Trip,
        int BoardIndex,
        int Index,
        Call Boarding,
        Call Alighting);

    private sealed record Call(
        TripOccurrence Trip,
        string TrainNumber,
        bool IsBus,
        int StationId,
        int StopSequence,
        TimeSpan Arrival,
        TimeSpan Departure,
        bool Pickup,
        bool DropOff);

    private sealed record Day(
        Dictionary<TripOccurrence, List<Call>> Trips,
        Dictionary<int, List<Call>> Departures,
        Dictionary<int, string> Names,
        Dictionary<int, TimeSpan> ChangeTimes);

    private readonly record struct Filters(
        TimeSpan? DepartAfter,
        TimeSpan? DepartBefore,
        TimeSpan? ArriveAfter,
        TimeSpan? ArriveBefore,
        bool RequireSameDayDeparture,
        TimeSpan? StrictBefore = null);
}
