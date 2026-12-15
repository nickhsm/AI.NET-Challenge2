using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TicketService.API.Auth;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.Repositories;

namespace TicketService.Tests;

public class AccountFilterTests
{
    private static readonly Account StoredAccount = new()
    {
        Id = Guid.CreateVersion7(),
        Email = "user@example.com",
        CreatedAt = DateTimeOffset.UtcNow
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic abc")]
    [InlineData("Bearer")]
    [InlineData("Bearer not-a-guid")]
    public async Task OnActionExecutionAsync_RejectsMissingOrMalformedHeaders(string? header)
    {
        var context = Context(header);
        var called = false;

        await Filter().OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.Equal("account-required", Assert.IsType<ProblemDetails>(result.Value).Title);
        Assert.False(called);
    }

    [Fact]
    public async Task OnActionExecutionAsync_RejectsAnUnknownAccount()
    {
        var context = Context($"Bearer {Guid.CreateVersion7()}");
        var called = false;

        await Filter().OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.Equal("unknown-account", Assert.IsType<ProblemDetails>(result.Value).Title);
        Assert.False(called);
    }

    [Fact]
    public async Task OnActionExecutionAsync_AcceptsAStoredAccount()
    {
        var context = Context($"Bearer {StoredAccount.Id}");
        var called = false;

        await Filter().OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });

        Assert.Null(context.Result);
        Assert.True(called);
        Assert.Equal(StoredAccount, context.HttpContext.Items[AccountFilter.AccountItemKey]);
    }

    private static AccountFilter Filter() => new(new StubAccountRepository());

    private static ActionExecutingContext Context(string? header)
    {
        var httpContext = new DefaultHttpContext();
        if (header is not null) httpContext.Request.Headers.Authorization = header;
        return new ActionExecutingContext(
            new ActionContext(httpContext, new RouteData(), new ActionDescriptor()),
            [],
            new Dictionary<string, object?>(),
            controller: null!);
    }

    private sealed class StubAccountRepository : IAccountRepository
    {
        public Task<Account> LoginAsync(string email, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Account?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(id == StoredAccount.Id ? StoredAccount : null);
    }
}
