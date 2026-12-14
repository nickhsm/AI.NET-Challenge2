namespace TicketService.Infrastructure.Exceptions;

public class UnknownStationException(string station, IReadOnlyList<string> candidates)
    : Exception($"Unknown station '{station}'.")
{
    public string Station { get; } = station;
    public IReadOnlyList<string> Candidates { get; } = candidates;
}
