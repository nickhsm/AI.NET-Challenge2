using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TicketService.Infrastructure.Repositories;

namespace TicketService.API.Auth;

public sealed class AccountFilter(IAccountRepository accounts) : IAsyncActionFilter
{
    public const string AccountItemKey = "Account";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var header = context.HttpContext.Request.Headers.Authorization.ToString();
        if (!TryParseAccountId(header, out var accountId))
        {
            context.Result = Unauthorized("account-required", "An Authorization: Bearer <accountId> header is required.");
            return;
        }

        var account = await accounts.FindByIdAsync(accountId, context.HttpContext.RequestAborted);
        if (account is null)
        {
            context.Result = Unauthorized("unknown-account", "The account does not exist.");
            return;
        }

        context.HttpContext.Items[AccountItemKey] = account;
        await next();
    }

    private static bool TryParseAccountId(string header, out Guid accountId)
    {
        accountId = Guid.Empty;
        if (!AuthenticationHeaderValue.TryParse(header, out var value)) return false;
        if (!string.Equals(value.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)) return false;
        return Guid.TryParse(value.Parameter, out accountId);
    }

    private static ObjectResult Unauthorized(string code, string detail) =>
        new(new ProblemDetails { Title = code, Detail = detail }) { StatusCode = StatusCodes.Status401Unauthorized };
}
