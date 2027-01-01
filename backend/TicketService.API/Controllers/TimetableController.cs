using Microsoft.AspNetCore.Mvc;
using TicketService.API.Mappers;
using TicketService.API.StationPhotos;
using TicketService.Contracts.Timetable;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Repositories;

namespace TicketService.API.Controllers;

[ApiController]
[Route("api")]
public class TimetableController(ITimetableRepository timetable, StationPhotoCatalog photos) : ControllerBase
{
    private const int DefaultLimit = 10;
    private const int MaxLimit = 500;

    [HttpGet("stations")]
    public async Task<ActionResult<IReadOnlyList<StationDto>>> Stations(string query, CancellationToken cancellationToken)
    {
        var stations = await timetable.SearchStationsAsync(query, cancellationToken);
        return Ok(stations.Select(station => station.ToStationDto()).ToList());
    }

    [HttpGet("stations/details")]
    public async Task<ActionResult<StationDetailsDto>> StationDetails(
        string station,
        DateTimeOffset? now,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(station) || now is not { Year: >= 2 and <= 9998 } instant)
            return BadRequest("Provide a station name and a valid current time.");

        var details = await timetable.FindStationDetailsAsync(station, instant, cancellationToken);
        return details is null
            ? Problem("unknown-station", $"Unknown station: {station}")
            : Ok(details.ToStationDetailsDto(photos));
    }

    [HttpGet("journeys")]
    public async Task<ActionResult<JourneysDto>> Journeys(
        string from,
        string to,
        DateOnly date,
        string? departAfter = null,
        string? departBefore = null,
        string? arriveAfter = null,
        string? arriveBefore = null,
        int limit = DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseTime(departAfter, out var departAfterTime) ||
            !TryParseTime(departBefore, out var departBeforeTime) ||
            !TryParseTime(arriveAfter, out var arriveAfterTime) ||
            !TryParseTime(arriveBefore, out var arriveBeforeTime))
            return Problem("invalid-time", "Times must be written as HH:mm, with hours above 24 for after midnight (24:30 = 00:30 the next day).");

        try
        {
            var journeys = await timetable.FindJourneysAsync(
                from, to, date, departAfterTime, departBeforeTime, arriveAfterTime, arriveBeforeTime, cancellationToken);

            return Ok(new JourneysDto(
                journeys.Count,
                journeys.Take(Math.Clamp(limit, 1, MaxLimit)).Select(journey => journey.ToJourneyDto(photos)).ToList()));
        }
        catch (UnknownStationException exception)
        {
            return Problem("unknown-station", exception.Message, ("candidates", exception.Candidates));
        }
        catch (OutsideTimetableCoverageException exception)
        {
            return Problem("outside-coverage", exception.Message,
                ("firstDate", exception.First), ("lastDate", exception.Last));
        }
        catch (TimetableEmptyException exception)
        {
            return Problem("timetable-empty", exception.Message);
        }
    }

    // GTFS keeps late-night times on their service date, so 24:30 means 00:30 the next morning.
    internal static bool TryParseTime(string? value, out TimeSpan? time)
    {
        time = null;
        if (string.IsNullOrWhiteSpace(value)) return true;

        var parts = value.Split(':');
        if (parts.Length is not (2 or 3) ||
            !int.TryParse(parts[0], out var hours) ||
            !int.TryParse(parts[1], out var minutes) ||
            hours is < 0 or > 46 ||
            minutes is < 0 or > 59)
            return false;

        var seconds = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out seconds) || seconds is < 0 or > 59))
            return false;

        time = new TimeSpan(hours, minutes, seconds);
        return true;
    }

    private ObjectResult Problem(string code, string detail, params (string Key, object Value)[] extensions)
    {
        var problem = new ProblemDetails { Title = code, Detail = detail };
        foreach (var (key, value) in extensions) problem.Extensions[key] = value;
        return UnprocessableEntity(problem);
    }
}
