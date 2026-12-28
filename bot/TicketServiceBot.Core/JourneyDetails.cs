namespace TicketServiceBot.Core;

internal sealed record JourneyDetails(JourneyLeg[] Legs);

internal sealed record JourneyLeg(
    string From, string To, string TrainNumber, DateTime Departure, DateTime Arrival, string[] StationNames, bool IsBus,
    string GtfsTripId, DateOnly ServiceDate, int BoardingStopSequence, int AlightingStopSequence);
