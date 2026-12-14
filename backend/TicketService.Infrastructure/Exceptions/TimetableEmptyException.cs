namespace TicketService.Infrastructure.Exceptions;

public class TimetableEmptyException() : Exception("The timetable is empty; seed the GTFS feed first.");
