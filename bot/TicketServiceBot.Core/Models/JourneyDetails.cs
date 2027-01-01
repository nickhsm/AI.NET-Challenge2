namespace TicketServiceBot.Core.Models;

internal sealed record JourneyDetails(
    JourneyLeg[] Legs, JourneyPhoto? DeparturePhoto = null, JourneyPhoto? ArrivalPhoto = null);

internal sealed record JourneyPhoto(string ImageUrl, JourneyPhotoCredit? Credit = null);

internal sealed record JourneyPhotoCredit(
    string Title, string Author, string? PreferredAttribution, string SourceUrl,
    string License, string? LicenseUrl, string Changes);

internal sealed record JourneyLeg(
    string From, string To, string TrainNumber, DateTime Departure, DateTime Arrival, string[] StationNames, bool IsBus,
    DateTime[]? IntermediateArrivalTimes = null, string? GtfsTripId = null, DateOnly? ServiceDate = null,
    int? BoardingStopSequence = null, int? AlightingStopSequence = null);
