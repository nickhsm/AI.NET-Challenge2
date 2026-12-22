namespace TicketService.Contracts.Timetable;

public record StationPhotoDto(string ImageUrl, StationPhotoCreditDto? Credit);

public record StationPhotoCreditDto(
    string Title,
    string Author,
    string? PreferredAttribution,
    string SourceUrl,
    string License,
    string? LicenseUrl,
    string Changes);
