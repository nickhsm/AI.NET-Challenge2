namespace TicketService.Infrastructure.Exceptions;

public class OutsideTimetableCoverageException(DateOnly date, DateOnly first, DateOnly last)
    : Exception($"No timetable data for {date:yyyy-MM-dd}; coverage is {first:yyyy-MM-dd} to {last:yyyy-MM-dd}.")
{
    public DateOnly Date { get; } = date;
    public DateOnly First { get; } = first;
    public DateOnly Last { get; } = last;
}
