using Microsoft.AspNetCore.Mvc;
using TicketService.API.Mappers;
using TicketService.Contracts.Accounts;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Repositories;

namespace TicketService.API.Controllers;

[ApiController]
[Route("api")]
public class AccountsController(IAccountRepository accounts) : ControllerBase
{
    [HttpPost("accounts/login")]
    public async Task<ActionResult<LoginResponseDto>> Login(LoginRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var account = await accounts.LoginAsync(request.Email ?? string.Empty, cancellationToken);
            return Ok(account.ToLoginResponseDto());
        }
        catch (InvalidEmailException exception)
        {
            return Problem("invalid-email", exception.Message);
        }
    }

    private ObjectResult Problem(string code, string detail) =>
        UnprocessableEntity(new ProblemDetails { Title = code, Detail = detail });
}
