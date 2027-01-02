using System.Net;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Tests;

public class AccountToolboxTests
{
    private static readonly Guid AccountId = Guid.Parse("019b3f2a-1111-7000-8000-000000000001");

    [Fact]
    public async Task Login_PostsEmailAndReturnsAccountId()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, $$"""{"accountId":"{{AccountId}}","email":"user@example.com"}"""));

        var result = await Toolbox(handler).LoginAsync("User@example.com");

        Assert.Equal(AccountToolbox.LoginStatus.Success, result.Status);
        Assert.Equal(AccountId, result.AccountId);
        Assert.Equal("user@example.com", result.Email);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("/api/accounts/login", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal("""{"email":"User@example.com"}""", handler.LastBody);
    }

    [Fact]
    public async Task Login_ReportsAnInvalidEmail()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.UnprocessableEntity, """{"title":"invalid-email"}"""));

        var result = await Toolbox(handler).LoginAsync("nope");

        Assert.Equal(AccountToolbox.LoginStatus.InvalidEmail, result.Status);
        Assert.Null(result.AccountId);
    }

    [Fact]
    public async Task Login_TreatsAnother422ProblemAsAFailure()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.UnprocessableEntity, """{"title":"something-else"}"""));

        var result = await Toolbox(handler).LoginAsync("user@example.com");

        Assert.Equal(AccountToolbox.LoginStatus.Failed, result.Status);
        Assert.Null(result.AccountId);
    }

    [Fact]
    public async Task Login_ReportsAnUnreachableBackend()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));

        var result = await Toolbox(handler).LoginAsync("user@example.com");

        Assert.Equal(AccountToolbox.LoginStatus.Failed, result.Status);
        Assert.Null(result.AccountId);
    }

    private static AccountToolbox Toolbox(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://tickets") });

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request);
        }
    }
}
