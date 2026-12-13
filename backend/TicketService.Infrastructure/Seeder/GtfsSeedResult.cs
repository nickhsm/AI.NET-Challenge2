namespace TicketService.Infrastructure.Seeder;

public record GtfsSeedResult(
    int Stations,
    int Platforms,
    int Routes,
    int Trips,
    int StopTimes,
    int Services,
    int ServiceDates,
    int Transfers);
