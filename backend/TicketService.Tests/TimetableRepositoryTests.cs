using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TicketService.API.Controllers;
using TicketService.API.StationPhotos;
using TicketService.Contracts.Timetable;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Repositories;

namespace TicketService.Tests;

public class TimetableRepositoryTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    internal static readonly DateOnly Monday = new(2026, 12, 21);

    [Fact]
    public async Task Journeys_ReturnsOrderedStationNamesAndTransportForEachLeg()
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);
        db.Routes.Add(new Route { Id = 2, GtfsRouteId = "R2", ShortName = "BUS", LongName = "Replacement bus", Type = 3 });
        AddTrip(db, 100, "100", ("Gent-Sint-Pieters", "07:40"), ("Lommel", "08:00"),
            ("Antwerpen-Centraal", "08:10"), ("Mol", "08:30"));
        AddTrip(db, 200, "200", ("Mol", "08:40"), ("Brussel-Noord", "09:00"),
            ("Gent-Sint-Pieters", "09:30"), ("Antwerpen-Centraal", "10:00"));
        db.Trips.Local.Single(trip => trip.Id == 200).RouteId = 2;
        await db.SaveChangesAsync();

        var response = await new TimetableController(Repository(), new StationPhotoCatalog())
            .Journeys("Lommel", "Gent-Sint-Pieters", Monday);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        var json = JsonSerializer.SerializeToElement(ok.Value, JsonSerializerOptions.Web);
        var journey = Assert.Single(json.GetProperty("journeys").EnumerateArray());
        Assert.Collection(journey.GetProperty("legs").EnumerateArray(),
            leg => AssertLeg(leg, false, ["Lommel", "Antwerpen-Centraal", "Mol"], Monday.ToDateTime(new TimeOnly(8, 10)), "T100", 2, 4),
            leg => AssertLeg(leg, true, ["Mol", "Brussel-Noord", "Gent-Sint-Pieters"], Monday.ToDateTime(new TimeOnly(9, 0)), "T200", 1, 3));

        static void AssertLeg(JsonElement leg, bool isBus, string[] stationNames, DateTime intermediateArrival,
            string tripId, int boardingStopSequence, int alightingStopSequence)
        {
            Assert.Equal(stationNames, leg.GetProperty("stationNames").EnumerateArray().Select(station => station.GetString()));
            Assert.Equal(isBus, leg.GetProperty("isBus").GetBoolean());
            Assert.Equal(intermediateArrival, Assert.Single(leg.GetProperty("intermediateArrivalTimes").EnumerateArray()).GetDateTime());
            Assert.Equal(tripId, leg.GetProperty("gtfsTripId").GetString());
            Assert.Equal("2026-12-21", leg.GetProperty("serviceDate").GetString());
            Assert.Equal(boardingStopSequence, leg.GetProperty("boardingStopSequence").GetInt32());
            Assert.Equal(alightingStopSequence, leg.GetProperty("alightingStopSequence").GetInt32());
        }
    }

    [Fact]
    public async Task FindJourneys_TreatsRailReplacementBusRouteAsBus()
    {
        await SeedAsync();
        var db = database.Context;
        db.Routes.Add(new Route { Id = 2, GtfsRouteId = "R2", ShortName = "BUS", LongName = "Replacement bus", Type = 714 });
        db.Trips.Local.Single(trip => trip.Id == 100).RouteId = 2;
        await db.SaveChangesAsync();

        var journey = Assert.Single(await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday, departBefore: TimeSpan.FromHours(8.5)));

        Assert.True(journey.Legs[0].IsBus);
    }

    [Fact]
    public async Task Journeys_UsesTheReviewedPhotoStatusOfEachEndpoint()
    {
        await SeedAsync();
        var db = database.Context;
        (await db.Stations.FindAsync(1))!.GtfsStopId = "gs:nmbssncb:S8832565";
        (await db.Stations.FindAsync(2))!.GtfsStopId = "gs:nmbssncb:S8832409";
        (await db.Stations.FindAsync(4))!.GtfsStopId = "gs:nmbssncb:S8812005";
        var placeholderStation = (await db.Stations.FindAsync(3))!;
        (placeholderStation.GtfsStopId, placeholderStation.NameNl, placeholderStation.NameFr) =
            ("gs:nmbssncb:S8821311", "Kontich-Lint", "Kontich-Lint");
        var foreignStation = (await db.Stations.FindAsync(5))!;
        (foreignStation.GtfsStopId, foreignStation.NameNl, foreignStation.NameFr) =
            ("nmbssncb:s-aixlachapelleouest", "Aken West", "Aix-la-Chapelle Ouest");
        await db.SaveChangesAsync();
        var controller = new TimetableController(Repository(), new StationPhotoCatalog());

        var result = await controller.Journeys("Lommel", "Brussel-Noord", Monday, limit: 1);
        var journey = Assert.Single(Assert.IsType<JourneysDto>(Assert.IsType<OkObjectResult>(result.Result).Value).Journeys);
        Assert.Equal(2, journey.Legs.Count);
        Assert.Equal(new StationPhotoDto(
            "https://nhticketservicebot.blob.core.windows.net/images/S8832565.jpg",
            new("Lommel - Station Lommel.jpg", "Sonuwe", null,
                "https://commons.wikimedia.org/wiki/File:Lommel_-_Station_Lommel.jpg",
                "CC BY-SA 3.0", "https://creativecommons.org/licenses/by-sa/3.0", "none")), journey.DeparturePhoto);
        Assert.Equal(new StationPhotoDto(
            "https://nhticketservicebot.blob.core.windows.net/images/S8812005.jpg",
            new("Brussels North station (DSCF7427).jpg", "Trougnouf (Benoit Brummer)", null,
                "https://commons.wikimedia.org/wiki/File:Brussels_North_station_(DSCF7427).jpg",
                "CC BY 4.0", "https://creativecommons.org/licenses/by/4.0", "none")), journey.ArrivalPhoto);

        result = await controller.Journeys("Lommel", "Kontich-Lint", Monday, limit: 1);
        var eligible = Assert.Single(Assert.IsType<JourneysDto>(Assert.IsType<OkObjectResult>(result.Result).Value).Journeys);
        var placeholder = Assert.IsType<StationPhotoDto>(eligible.ArrivalPhoto);
        Assert.Equal("https://nhticketservicebot.blob.core.windows.net/images/belgian-station-placeholder.png", placeholder.ImageUrl);
        Assert.Null(placeholder.Credit);

        result = await controller.Journeys("Lommel", "Aken West", Monday);
        var outside = Assert.Single(Assert.IsType<JourneysDto>(Assert.IsType<OkObjectResult>(result.Result).Value).Journeys);
        Assert.Null(outside.ArrivalPhoto);
    }

    [Fact]
    public async Task StationDetails_ShowsBoardableDeparturesAndScheduledRailNeighbours()
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);
        db.ServiceDates.Add(new ServiceDate { ServiceId = 1, Date = Monday.AddDays(1) });
        db.Routes.Add(new Route { Id = 2, GtfsRouteId = "R2", ShortName = "BUS", LongName = "Replacement bus", Type = 714 });
        AddTrip(db, 100, "100", ("Lommel", "23:50"), ("Mol", "24:10"), ("Antwerpen-Centraal", "25:00"));
        AddTrip(db, 200, "200", ("Lommel", "24:20"), ("Antwerpen-Centraal", "25:15"));
        AddTrip(db, 300, "300", ("Brussel-Noord", "22:30"), ("Lommel", "23:55"));
        AddTrip(db, 400, "400", ("Lommel", "24:00"), ("Mol", "24:15"));
        AddTrip(db, 500, "500", ("Lommel", "23:45"), ("Gent-Sint-Pieters", "25:00"));
        AddTrip(db, 600, "600", ("Lommel", "06:00"), ("Mol", "06:20"));
        AddTrip(db, 700, "700", ("Lommel", "07:00"), ("Mol", "07:20"));
        AddTrip(db, 800, "800", ("Lommel", "08:00"), ("Mol", "08:20"));
        AddTrip(db, 900, "900", ("Lommel", "09:00"), ("Mol", "09:20"));
        db.StopTimes.Local.Single(stop => stop.TripId == 400 && stop.StopSequence == 1).PickupType = 1;
        db.Trips.Local.Single(trip => trip.Id == 500).RouteId = 2;
        await db.SaveChangesAsync();

        var response = await new TimetableController(Repository(), new StationPhotoCatalog())
            .StationDetails("Lommel", new DateTimeOffset(2026, 12, 21, 23, 45, 0, TimeSpan.FromHours(1)));
        var station = Assert.IsType<StationDetailsDto>(Assert.IsType<OkObjectResult>(response.Result).Value);

        Assert.EndsWith("belgian-station-placeholder.png", station.Photo.ImageUrl);
        Assert.Equal(["100", "200", "600", "700", "800"], station.Departures.Select(item => item.TrainNumber));
        Assert.Equal("Antwerpen-Centraal", station.Departures[0].Destination);
        Assert.Equal(new DateTime(2026, 12, 22, 0, 20, 0), station.Departures[1].Departure);
        Assert.True(station.HasMoreDepartures);
        Assert.Equal(["Antwerpen-Centraal", "Brussel-Noord", "Mol"], station.EstimatedNeighbours);
    }

    [Fact]
    public async Task StationDetails_IncludesAnEarlyServiceForTheSpringClockChange()
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);
        db.ServiceDates.Add(new ServiceDate { ServiceId = 1, Date = new DateOnly(2027, 3, 28) });
        AddTrip(db, 100, "100", ("Lommel", "00:30"), ("Mol", "00:50"));
        AddTrip(db, 200, "200", ("Lommel", "01:00"), ("Mol", "01:20"));
        await db.SaveChangesAsync();

        var response = await new TimetableController(Repository(), new StationPhotoCatalog())
            .StationDetails("Lommel", new DateTimeOffset(2027, 3, 26, 23, 45, 0, TimeSpan.FromHours(1)));
        var station = Assert.IsType<StationDetailsDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var departure = Assert.Single(station.Departures);
        Assert.Equal("100", departure.TrainNumber);
        Assert.Equal(new DateTime(2027, 3, 27, 23, 30, 0), departure.Departure);
    }

    [Theory]
    [InlineData("2026-12-21T00:00:00+01:00", "full", 0)]
    [InlineData("2026-12-28T23:00:00+01:00", "partial", 1)]
    [InlineData("2026-12-29T00:00:00+01:00", "partial", 1)]
    [InlineData("2026-12-29T01:00:00+01:00", "unavailable", 0)]
    public async Task StationDetails_DistinguishesFeedCoverageFromAnEmptyStation(
        string now, string expectedCoverage, int expectedDepartures)
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);
        AddTrip(db, 100, "100", ("Lommel", "24:20"), ("Mol", "24:50"));
        await db.SaveChangesAsync();

        var response = await new TimetableController(Repository(), new StationPhotoCatalog())
            .StationDetails("Lommel", DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));
        var station = Assert.IsType<StationDetailsDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var json = JsonSerializer.SerializeToElement(station, JsonSerializerOptions.Web);

        Assert.Equal(expectedDepartures, station.Departures.Count);
        Assert.Equal(expectedCoverage, json.GetProperty("departureCoverage").GetString());
    }

    [Fact]
    public async Task FindJourneys_ReturnsOnlyDirectJourneysWhenTheyExist()
    {
        await SeedAsync();

        var journeys = await Repository().FindJourneysAsync("Lommel", "Antwerpen-Centraal", Monday);

        Assert.Equal(3, journeys.Count);
        Assert.All(journeys, journey => Assert.Equal(0, journey.Changes));
        Assert.Equal(["08:00", "10:00", "11:00"], journeys.Select(journey => journey.Legs[0].Departure.ToString("HH:mm")));
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0), journeys[0].Legs[0].Arrival);
        Assert.Equal("100", journeys[0].Legs[0].TrainNumber);
    }

    [Fact]
    public async Task FindJourneys_KeepsAnEarlierConnectionWhenADirectJourneyExists()
    {
        await SeedAsync();

        var journeys = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday, departAfter: TimeSpan.FromMinutes(7 * 60 + 30));

        Assert.Equal(4, journeys.Count);
        Assert.Equal(["200", "310"], journeys[0].Legs.Select(leg => leg.TrainNumber));
        Assert.Equal(1, journeys[0].Changes);
        Assert.Equal(new DateTime(2026, 12, 21, 7, 30, 0), journeys[0].Legs[0].Departure);
        Assert.Equal(
            ["07:30", "08:00", "10:00", "11:00"],
            journeys.Select(journey => journey.Legs[0].Departure.ToString("HH:mm")));
    }

    [Fact]
    public async Task FindJourneys_FallsBackToAChangeAndRespectsTheChangeTime()
    {
        await SeedAsync();

        var journeys = await Repository().FindJourneysAsync("Lommel", "Brussel-Noord", Monday);

        Assert.Equal(3, journeys.Count);
        Assert.All(journeys, journey => Assert.Equal(1, journey.Changes));

        // The 93 minute wait in Mol is legal; the three minute one (train 320 into 335) is not.
        Assert.Equal(["200", "335"], journeys[0].Legs.Select(leg => leg.TrainNumber));
        Assert.Equal(new DateTime(2026, 12, 21, 10, 20, 0), journeys[0].Legs[^1].Arrival);
        Assert.DoesNotContain(journeys, journey => journey.Legs.Select(leg => leg.TrainNumber).SequenceEqual(["320", "335"]));

        // The same first train also connects to 330, so that journey is not hidden by the faster one.
        Assert.Contains(journeys, journey => journey.Legs.Select(leg => leg.TrainNumber).SequenceEqual(["200", "330"]));
    }

    [Fact]
    public async Task FindJourneys_ReachesATrainThatOnlyALaterArrivalCanCatch()
    {
        await SeedTightChangeWindowAsync();

        var journey = Assert.Single(await Repository().FindJourneysAsync("Lommel", "Brussel-Noord", Monday));

        // The 08:40 arrival in Antwerpen is too early for the 11:00 train; the 10:20 arrival catches it.
        Assert.Equal(["200", "310", "400"], journey.Legs.Select(leg => leg.TrainNumber));
        Assert.Equal(new DateTime(2026, 12, 21, 11, 40, 0), journey.Legs[^1].Arrival);
    }

    [Fact]
    public async Task FindJourneys_KeepsTrainsThatArriveAfterMidnightOnTheirServiceDate()
    {
        await SeedAsync();

        var journey = Assert.Single(await Repository().FindJourneysAsync("Lommel", "Gent-Sint-Pieters", Monday));

        Assert.Equal(Monday, journey.Date);
        Assert.Equal(new DateTime(2026, 12, 22, 1, 10, 0), journey.Legs[^1].Arrival);
    }

    [Fact]
    public async Task FindJourneys_ReachesThePreviousServiceDatesTrainThatHasNotLeftYet()
    {
        await SeedAsync();
        var db = database.Context;
        AddTrip(db, 410, "410", ("Lommel", "24:30"), ("Antwerpen-Centraal", "25:30"));
        await db.SaveChangesAsync();

        var journeys = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 22), departAfter: TimeSpan.FromMinutes(15));

        var journey = Assert.Single(journeys);
        Assert.Equal(new DateOnly(2026, 12, 22), journey.Date);
        Assert.Equal(new DateTime(2026, 12, 22, 0, 30, 0), journey.Legs[0].Departure);

        var afterItLeft = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 22), departAfter: TimeSpan.FromMinutes(45));
        Assert.Empty(afterItLeft);
    }

    [Fact]
    public async Task FindJourneys_FindsBothOccurrencesOfAServiceActiveOnBothDays()
    {
        await SeedAsync();
        var db = database.Context;
        db.ServiceDates.Add(new ServiceDate { ServiceId = 1, Date = new DateOnly(2026, 12, 22) });
        AddTrip(db, 410, "410", ("Lommel", "24:30"), ("Brussel-Noord", "25:30"));
        await db.SaveChangesAsync();

        var journeys = await Repository().FindJourneysAsync(
            "Lommel", "Brussel-Noord", new DateOnly(2026, 12, 22), departAfter: TimeSpan.FromMinutes(15));

        Assert.Equal(2, journeys.Count);
        Assert.Equal(new DateTime(2026, 12, 22, 0, 30, 0), journeys[0].Legs[0].Departure);
        Assert.Equal(new DateTime(2026, 12, 22, 1, 30, 0), journeys[0].Legs[0].Arrival);
        Assert.Equal("T410", journeys[0].Legs[0].GtfsTripId);
        Assert.Equal(Monday, journeys[0].Legs[0].ServiceDate);
        Assert.Equal(new DateTime(2026, 12, 23, 0, 30, 0), journeys[1].Legs[0].Departure);
        Assert.Equal(new DateTime(2026, 12, 23, 1, 30, 0), journeys[1].Legs[0].Arrival);
        Assert.Equal("T410", journeys[1].Legs[0].GtfsTripId);
        Assert.Equal(new DateOnly(2026, 12, 22), journeys[1].Legs[0].ServiceDate);
    }

    [Fact]
    public async Task FindJourneys_FindsTheLastServiceDatesTrainAfterMidnight()
    {
        await SeedAsync();
        var db = database.Context;
        AddTrip(db, 410, "410", ("Lommel", "24:30"), ("Antwerpen-Centraal", "25:30"));
        await db.SaveChangesAsync();

        var journeys = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 29), departAfter: TimeSpan.FromMinutes(15));

        var journey = Assert.Single(journeys);
        Assert.Equal(new DateTime(2026, 12, 29, 0, 30, 0), journey.Legs[0].Departure);
        Assert.Equal(new DateTime(2026, 12, 29, 1, 30, 0), journey.Legs[^1].Arrival);

        await Assert.ThrowsAsync<OutsideTimetableCoverageException>(() =>
            Repository().FindJourneysAsync(
                "Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 29), departAfter: TimeSpan.FromHours(14)));
        await Assert.ThrowsAsync<OutsideTimetableCoverageException>(() =>
            Repository().FindJourneysAsync("Antwerpen-Centraal", "Lommel", new DateOnly(2026, 12, 29)));
        await Assert.ThrowsAsync<OutsideTimetableCoverageException>(() =>
            Repository().FindJourneysAsync("Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 30)));
    }

    [Fact]
    public async Task FindJourneys_TreatsEqualDepartureBoundsAsInclusive()
    {
        await SeedAsync();
        var db = database.Context;
        AddTrip(db, 425, "425", ("Lommel", "07:59:59"), ("Antwerpen-Centraal", "09:00:00"));
        AddTrip(db, 426, "426", ("Lommel", "08:00:01"), ("Antwerpen-Centraal", "09:00:00"));
        await db.SaveChangesAsync();

        var journeys = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday,
            departAfter: new TimeSpan(8, 0, 0), departBefore: new TimeSpan(8, 0, 0));

        var journey = Assert.Single(journeys);
        Assert.Equal("100", journey.Legs[0].TrainNumber);
    }

    [Fact]
    public async Task FindJourneys_UsesSecondPrecisionAndExcludesMidnightFromToday()
    {
        await SeedAsync();
        var db = database.Context;
        AddTrip(db, 410, "410", ("Lommel", "13:04:00"), ("Antwerpen-Centraal", "13:30:00"));
        AddTrip(db, 420, "420", ("Lommel", "23:59:59"), ("Antwerpen-Centraal", "24:30:00"));
        AddTrip(db, 430, "430", ("Lommel", "24:00:00"), ("Antwerpen-Centraal", "24:30:00"));
        await db.SaveChangesAsync();

        var atTheMinute = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday,
            departAfter: new TimeSpan(13, 4, 0), departBefore: TimeSpan.FromDays(1));
        Assert.Equal(["410", "420"], atTheMinute.Select(journey => journey.Legs[0].TrainNumber));

        var afterItLeft = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday,
            departAfter: new TimeSpan(13, 4, 59), departBefore: TimeSpan.FromDays(1));
        var journey = Assert.Single(afterItLeft);
        Assert.Equal("420", journey.Legs[0].TrainNumber);
    }

    [Fact]
    public async Task FindJourneys_AppliesTheDepartureAndArrivalFilters()
    {
        await SeedAsync();

        var laterThanEight = await Repository().FindJourneysAsync(
            "Lommel", "Antwerpen-Centraal", Monday, departAfter: TimeSpan.FromHours(8.5));
        Assert.Equal(2, laterThanEight.Count);

        var afterMidnight = await Repository().FindJourneysAsync(
            "Lommel", "Gent-Sint-Pieters", Monday, arriveAfter: TimeSpan.FromHours(24));
        Assert.Single(afterMidnight);

        var beforeMidnight = await Repository().FindJourneysAsync(
            "Lommel", "Gent-Sint-Pieters", Monday, arriveBefore: TimeSpan.FromHours(1));
        Assert.Empty(beforeMidnight);
    }

    [Fact]
    public async Task FindJourneys_RejectsDatesOutsideTheTimetableCoverage()
    {
        await SeedAsync();

        var exception = await Assert.ThrowsAsync<OutsideTimetableCoverageException>(() =>
            Repository().FindJourneysAsync("Lommel", "Antwerpen-Centraal", new DateOnly(2026, 12, 2)));

        Assert.Equal(new DateOnly(2026, 12, 21), exception.First);
        Assert.Equal(new DateOnly(2026, 12, 28), exception.Last);
    }

    [Fact]
    public async Task FindJourneys_RejectsAnEmptyTimetable()
    {
        await database.ResetAsync();

        await Assert.ThrowsAsync<TimetableEmptyException>(() =>
            Repository().FindJourneysAsync("Lommel", "Antwerpen-Centraal", Monday));
    }

    [Fact]
    public async Task FindJourneys_SuggestsStationsForAnUnknownName()
    {
        await SeedAsync();

        var exception = await Assert.ThrowsAsync<UnknownStationException>(() =>
            Repository().FindJourneysAsync("Lommel", "Antwerpn", Monday));

        Assert.Contains("Antwerpen-Centraal", exception.Candidates);
    }

    [Fact]
    public async Task SearchStations_RanksTheClosestNameFirst()
    {
        await SeedAsync();

        var stations = await Repository().SearchStationsAsync("antw");

        Assert.Equal("Antwerpen-Centraal", stations[0].NameNl);
    }

    [Theory]
    [InlineData("Antwerpen-Centraal", "antw", true)]
    [InlineData("Antwerpen-Centraal", "antwerpn", true)]
    [InlineData("Antwerpen-Centraal", "lommel", false)]
    public void Score_MatchesCharactersInOrder(string text, string query, bool matches)
    {
        Assert.Equal(matches, TimetableRepository.Score(text, query) > 0);
    }

    private TimetableRepository Repository() => new(database.Context);

    private async Task SeedAsync()
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);

        AddTrip(db, 100, "100", ("Lommel", "08:00"), ("Antwerpen-Centraal", "09:00"));
        AddTrip(db, 110, "110", ("Lommel", "10:00"), ("Antwerpen-Centraal", "11:00"));
        AddTrip(db, 120, "120", ("Lommel", "11:00"), ("Antwerpen-Centraal", "12:00"));
        AddTrip(db, 200, "200", ("Lommel", "07:30"), ("Mol", "08:00"));
        AddTrip(db, 300, "300", ("Mol", "08:04"), ("Antwerpen-Centraal", "09:00"));
        AddTrip(db, 310, "310", ("Mol", "08:10"), ("Antwerpen-Centraal", "09:10"));
        AddTrip(db, 320, "320", ("Lommel", "09:00"), ("Mol", "09:30"));
        AddTrip(db, 335, "335", ("Mol", "09:33"), ("Brussel-Noord", "10:20"));
        AddTrip(db, 330, "330", ("Mol", "09:40"), ("Brussel-Noord", "10:30"));
        AddTrip(db, 400, "400", ("Lommel", "23:30"), ("Gent-Sint-Pieters", "25:10"));

        await db.SaveChangesAsync();
    }

    private async Task SeedTightChangeWindowAsync()
    {
        await database.ResetAsync();
        var db = database.Context;
        SeedNetwork(db);

        AddTrip(db, 200, "200", ("Lommel", "07:30"), ("Mol", "08:00"));
        AddTrip(db, 300, "300", ("Mol", "08:10"), ("Antwerpen-Centraal", "08:40"));
        AddTrip(db, 310, "310", ("Mol", "09:40"), ("Antwerpen-Centraal", "10:20"));
        AddTrip(db, 400, "400", ("Antwerpen-Centraal", "11:00"), ("Brussel-Noord", "11:40"));

        await db.SaveChangesAsync();
    }

    internal static void SeedNetwork(TicketServiceDbContext db)
    {
        db.Stations.AddRange(
            new Station { Id = 1, GtfsStopId = "S1", NameNl = "Lommel", NameFr = "Lommel", MinChangeTime = TimeSpan.FromMinutes(5) },
            new Station { Id = 2, GtfsStopId = "S2", NameNl = "Mol", NameFr = "Mol", MinChangeTime = TimeSpan.FromMinutes(5) },
            new Station { Id = 3, GtfsStopId = "S3", NameNl = "Antwerpen-Centraal", NameFr = "Anvers-Central", MinChangeTime = TimeSpan.FromMinutes(5) },
            new Station { Id = 4, GtfsStopId = "S4", NameNl = "Brussel-Noord", NameFr = "Bruxelles-Nord", MinChangeTime = TimeSpan.FromMinutes(5) },
            new Station { Id = 5, GtfsStopId = "S5", NameNl = "Gent-Sint-Pieters", NameFr = "Gand-Saint-Pierre", MinChangeTime = TimeSpan.FromMinutes(5) });

        db.Platforms.AddRange(
            new Platform { Id = 1, GtfsStopId = "P1", StationId = 1 },
            new Platform { Id = 2, GtfsStopId = "P2", StationId = 2 },
            new Platform { Id = 3, GtfsStopId = "P3", StationId = 3 },
            new Platform { Id = 4, GtfsStopId = "P4", StationId = 4 },
            new Platform { Id = 5, GtfsStopId = "P5", StationId = 5 });

        db.Routes.Add(new Route { Id = 1, GtfsRouteId = "R1", ShortName = "IC", LongName = "Intercity", Type = 2 });
        db.Services.Add(new Service { Id = 1, GtfsServiceId = "SVC1" });
        db.ServiceDates.AddRange(
            new ServiceDate { ServiceId = 1, Date = Monday },
            new ServiceDate { ServiceId = 1, Date = new DateOnly(2026, 12, 28) });
    }

    internal static void AddTrip(
        TicketServiceDbContext db,
        int id,
        string trainNumber,
        params (string Station, string Time)[] stops)
    {
        db.Trips.Add(new Trip
        {
            Id = id,
            GtfsTripId = $"T{id}",
            RouteId = 1,
            ServiceId = 1,
            TrainNumber = trainNumber,
            Headsign = stops[^1].Station
        });

        for (var index = 0; index < stops.Length; index++)
        {
            var (station, time) = stops[index];
            db.StopTimes.Add(new StopTime
            {
                TripId = id,
                PlatformId = PlatformId(station),
                StopSequence = index + 1,
                ArrivalTime = Time(time),
                DepartureTime = Time(time),
                PickupType = 0,
                DropOffType = 0
            });
        }
    }

    private static TimeSpan Time(string value)
    {
        var parts = value.Split(':');
        return new TimeSpan(
            int.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture),
            parts.Length == 3 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0);
    }

    private static int PlatformId(string station) => station switch
    {
        "Lommel" => 1,
        "Mol" => 2,
        "Antwerpen-Centraal" => 3,
        "Brussel-Noord" => 4,
        "Gent-Sint-Pieters" => 5,
        _ => throw new ArgumentOutOfRangeException(nameof(station), station, null)
    };
}
