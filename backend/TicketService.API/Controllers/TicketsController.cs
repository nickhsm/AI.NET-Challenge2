using Microsoft.AspNetCore.Mvc;
using TicketService.API.Auth;
using TicketService.Contracts.Tickets;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Repositories;

namespace TicketService.API.Controllers;

[ApiController]
[Route("api/tickets")]
public class TicketsController(ITicketRepository tickets) : ControllerBase
{
    [HttpGet]
    [RequireAccount]
    public async Task<ActionResult<IReadOnlyList<TicketDto>>> List(CancellationToken cancellationToken)
    {
        var account = (Account)HttpContext.Items[AccountFilter.AccountItemKey]!;
        var result = await tickets.ListAsync(account.Id, cancellationToken);
        return Ok(result.Select(ticket => new TicketDto(ticket.Id, ticket.From, ticket.To, ticket.Date, ticket.Revision)).ToList());
    }

    [HttpPatch("{id:guid}")]
    [RequireAccount]
    public async Task<ActionResult<TicketDto>> Change(Guid id, ChangeTicketRequestDto request, CancellationToken cancellationToken)
    {
        if (request.OriginalDate is not { } originalDate || request.NewDate is not { } newDate || request.Revision is not { } revision || revision < 0)
            return Problem(statusCode: 400, title: "invalid-ticket-change");
        var account = (Account)HttpContext.Items[AccountFilter.AccountItemKey]!;
        try
        {
            var ticket = await tickets.ChangeDateAsync(account.Id, id, originalDate, newDate, revision, cancellationToken);
            if (ticket is null)
                return Problem(statusCode: 409, title: "ticket-change-unavailable");
            return Ok(new TicketDto(ticket.Id, ticket.From, ticket.To, ticket.Date, ticket.Revision));
        }
        catch (Exception exception) when (exception is UnknownStationException or OutsideTimetableCoverageException or TimetableEmptyException)
        {
            return Problem(statusCode: 409, title: "ticket-change-unavailable");
        }
    }

    [HttpPost]
    [RequireAccount]
    public async Task<ActionResult<TicketDto>> Purchase(PurchaseTicketRequestDto request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.From) || string.IsNullOrWhiteSpace(request.To) ||
            request.Date is not { } date || request.OperationId is not { } operationId ||
            !TimetableController.TryParseTime(request.DepartAfter, out var departAfter) ||
            !TimetableController.TryParseTime(request.DepartBefore, out var departBefore) ||
            !TimetableController.TryParseTime(request.ArriveAfter, out var arriveAfter) ||
            !TimetableController.TryParseTime(request.ArriveBefore, out var arriveBefore))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "invalid-ticket",
                detail: "The origin, destination, travel date, operation ID and time filters are required and must be valid.");

        var account = (Account)HttpContext.Items[AccountFilter.AccountItemKey]!;
        try
        {
            var ticket = await tickets.PurchaseAsync(account.Id, request.From.Trim(), request.To.Trim(), date, operationId,
                departAfter, departBefore, arriveAfter, arriveBefore, cancellationToken);
            if (ticket is null)
                return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "no-journey",
                    detail: "The timetable has no complete journey between these stations on that date.");

            return StatusCode(StatusCodes.Status201Created, new TicketDto(ticket.Id, ticket.From, ticket.To, ticket.Date, ticket.Revision));
        }
        catch (TicketOperationConflictException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "operation-id-conflict", detail: exception.Message);
        }
        catch (UnknownStationException exception)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "unknown-station", detail: exception.Message,
                extensions: new Dictionary<string, object?> { ["candidates"] = exception.Candidates });
        }
        catch (OutsideTimetableCoverageException exception)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "outside-coverage", detail: exception.Message,
                extensions: new Dictionary<string, object?> { ["firstDate"] = exception.First, ["lastDate"] = exception.Last });
        }
        catch (TimetableEmptyException exception)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "timetable-empty", detail: exception.Message);
        }
    }
}
