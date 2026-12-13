using Microsoft.AspNetCore.Mvc;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Seeder;

namespace TicketService.API.Controllers;

[ApiController]
[Route("api/dev")]
public class DevController(GtfsSeeder seeder, IWebHostEnvironment environment) : ControllerBase
{
    [HttpPost("seed-gtfs")]
    public async Task<ActionResult<GtfsSeedResult>> SeedGtfs(CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return NotFound();

        try
        {
            return await seeder.SeedAsync(cancellationToken);
        }
        catch (GtfsSeedConflictException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }
}
