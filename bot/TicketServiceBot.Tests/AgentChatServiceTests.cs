using System.Net;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using TicketServiceBot.Core.Conversation;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Tests;

public class AgentChatServiceTests
{
    private static readonly Guid AccountId = Guid.Parse("019b3f2a-1111-7000-8000-000000000001");
    private static readonly JsonElement BuyTicketArgs = JsonSerializer.SerializeToElement(new { from = "Lommel", to = "Antwerpen" });

    [Fact]
    public async Task ChangingTicket_RequiresSelectionAndConfirmationBeforeSaving()
    {
        var ticketId = Guid.Parse("019b3f2a-1111-7000-8000-000000000002");
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/accounts/login" => LoginOk(),
            "/api/tickets" => Json(HttpStatusCode.OK, $$"""[{"id":"{{ticketId}}","from":"Lommel","to":"Mol","date":"2030-01-01","revision":0}]"""),
            _ => Json(HttpStatusCode.OK, $$"""{"id":"{{ticketId}}","from":"Lommel","to":"Mol","date":"2030-01-02","revision":1}""")
        });
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketChangeToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "change ticket") await toolbox.StartChange("Lommel", "Mol", "2030-01-02");
        });
        var service = Service(agent, backend, guard);
        await service.GetChatResponseAsync("session", "$login user@example.com");

        var selection = await service.GetChatResponseAsync("session", "change ticket");
        Assert.Contains("Lommel", selection);
        Assert.DoesNotContain(backend.Requests, request => request.Method == HttpMethod.Patch);
        var preview = await service.GetChatResponseAsync("session", "1");
        Assert.Contains("2030-01-01", preview);
        Assert.Contains("2030-01-02", preview);
        Assert.DoesNotContain(backend.Requests, request => request.Method == HttpMethod.Patch);
        var confirmation = await service.GetChatResponseAsync("session", "yes");
        using var resultCard = JsonDocument.Parse(confirmation);
        Assert.Equal("AdaptiveCard", resultCard.RootElement.GetProperty("type").GetString());
        var rows = resultCard.RootElement.GetProperty("body").EnumerateArray()
            .Select(row => row.GetProperty("text").GetString()).ToArray();
        Assert.Equal(new[] { "Ticket gewijzigd", "Dagticket", $"Ticket-ID: {ticketId}",
            "Lommel → Mol", "Reisdatum: 2030-01-02" }, rows);
        Assert.Single(backend.Requests, request => request.Method == HttpMethod.Patch);
        var save = Assert.Single(backend.Requests, request => request.Method == HttpMethod.Patch);
        Assert.Equal(0, JsonDocument.Parse(save.Body).RootElement.GetProperty("revision").GetInt64());
        await service.GetChatResponseAsync("session", "yes");
        Assert.Single(backend.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task ChangingTicket_ServerErrorReportsAnUnknownOutcomeAndDoesNotRetry()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/accounts/login" => LoginOk(),
            "/api/tickets" => Json(HttpStatusCode.OK, """[{"id":"019b3f2a-1111-7000-8000-000000000002","from":"Lommel","to":"Mol","date":"2030-01-01","revision":0}]"""),
            _ => Json(HttpStatusCode.InternalServerError, "{}")
        });
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketChangeToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "change ticket") await toolbox.StartChange("Lommel", "Mol", "2030-01-02");
        });
        var service = Service(agent, backend, guard);
        await service.GetChatResponseAsync("session", "$login user@example.com");
        await service.GetChatResponseAsync("session", "change ticket");
        await service.GetChatResponseAsync("session", "1");

        var reply = await service.GetChatResponseAsync("session", "yes");
        Assert.Contains("onbekend", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tickets", reply, StringComparison.OrdinalIgnoreCase);
        await service.GetChatResponseAsync("session", "yes");
        Assert.Single(backend.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task ChangingTicket_ResumesSelectionAfterLogin()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """[{"id":"019b3f2a-1111-7000-8000-000000000002","from":"Lommel","to":"Mol","date":"2030-01-01","revision":0}]"""));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketChangeToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "change ticket") await toolbox.StartChange("Lommel", "Mol", "2030-01-02");
        });
        var service = Service(agent, backend, guard);

        var login = await service.GetChatResponseAsync("session", "change ticket");
        Assert.Contains("e-mailadres", login);
        Assert.DoesNotContain(backend.Requests, request => request.Path == "/api/tickets");
        var selection = await service.GetChatResponseAsync("session", "user@example.com");
        Assert.Contains("Lommel", selection);
        Assert.Contains("1.", selection);
        Assert.DoesNotContain(backend.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task ChangingTicket_RejectionAcceptsAnotherDateWithoutChangingTicket()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """[{"id":"019b3f2a-1111-7000-8000-000000000002","from":"Lommel","to":"Mol","date":"2030-01-01","revision":0}]"""));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketChangeToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "change ticket") await toolbox.StartChange("Lommel", "Mol", "2030-01-02");
        });
        var service = Service(agent, backend, guard);
        await service.GetChatResponseAsync("session", "$login user@example.com");
        await service.GetChatResponseAsync("session", "change ticket");
        await service.GetChatResponseAsync("session", "1");

        var rejection = await service.GetChatResponseAsync("session", "no");
        Assert.Contains("datum", rejection, StringComparison.OrdinalIgnoreCase);
        var preview = await service.GetChatResponseAsync("session", "2030-01-03");
        Assert.Contains("2030-01-01", preview);
        Assert.Contains("2030-01-03", preview);
        Assert.DoesNotContain(backend.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task ChangingTicket_AccountRejectionNeverReplaysConfirmationAfterLogin()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/accounts/login" => LoginOk(),
            "/api/tickets" => Json(HttpStatusCode.OK, """[{"id":"019b3f2a-1111-7000-8000-000000000002","from":"Lommel","to":"Mol","date":"2030-01-01","revision":0}]"""),
            _ => Json(HttpStatusCode.Unauthorized, """{"title":"unknown-account"}""")
        });
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketChangeToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "change ticket") await toolbox.StartChange("Lommel", "Mol", "2030-01-02");
        });
        var service = Service(agent, backend, guard);
        await service.GetChatResponseAsync("session", "$login user@example.com");
        await service.GetChatResponseAsync("session", "change ticket");
        await service.GetChatResponseAsync("session", "1");
        var rejected = await service.GetChatResponseAsync("session", "yes");
        Assert.Contains("e-mailadres", rejected);
        await service.GetChatResponseAsync("session", "user@example.com");
        Assert.Single(backend.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task ViewingTickets_WhileLoggedOutPromptsAndShowsTicketsAfterLogin()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """[{"id":"019b3f2a-1111-7000-8000-000000000002","from":"Lommel","to":"Mol","date":"2026-12-21"}]"""));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketToolbox(guard);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "show tickets") toolbox.ListTickets();
            await Task.CompletedTask;
        });
        var service = Service(agent, backend, guard);

        var prompt = await service.GetChatResponseAsync("session-1", "show tickets");
        Assert.Contains("e-mailadres", prompt);
        Assert.DoesNotContain(backend.Requests, request => request.Path == "/api/tickets");

        var reply = await service.GetChatResponseAsync("session-1", "user@example.com");
        Assert.Contains("Lommel", reply);
        Assert.Contains("Mol", reply);
        Assert.Contains("21/12/2026", reply);
        var request = Assert.Single(backend.Requests, request => request.Path == "/api/tickets");
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"Bearer {AccountId}", request.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[]", "Je hebt geen tickets.")]
    [InlineData(HttpStatusCode.InternalServerError, "{}", "Je tickets konden niet worden opgehaald.")]
    [InlineData(HttpStatusCode.OK, "not json", "Je tickets konden niet worden opgehaald.")]
    public async Task ViewingTickets_ReportsEmptyAndUnavailableResults(HttpStatusCode status, string body, string expected)
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(status, body));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketToolbox(guard);
        string? toolResult = null;
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "show tickets") toolResult = toolbox.ListTickets();
            await Task.CompletedTask;
        }, reply: _ => toolResult ?? "");
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "$login user@example.com");
        var reply = await service.GetChatResponseAsync("session-1", "show tickets");

        Assert.DoesNotContain(expected, toolResult);
        Assert.Contains(expected, reply);
        var request = Assert.Single(backend.Requests, request => request.Path == "/api/tickets");
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"Bearer {AccountId}", request.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[]", "Je hebt geen tickets.")]
    [InlineData(HttpStatusCode.InternalServerError, "{}", "Je tickets konden niet worden opgehaald. Probeer het later opnieuw.")]
    public async Task ViewingTickets_AfterLoginReplay_ReportsResultsInDutch(HttpStatusCode status, string body, string expected)
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk() : Json(status, body));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketToolbox(guard);
        var agent = new FakeAgent(onRun: message =>
        {
            if (message == "show tickets") toolbox.ListTickets();
            return Task.CompletedTask;
        });
        var service = Service(agent, backend, guard);

        Assert.Contains("e-mailadres", await service.GetChatResponseAsync("session-1", "show tickets"));
        Assert.Equal($"Je bent ingelogd als user@example.com.\n{expected}",
            await service.GetChatResponseAsync("session-1", "user@example.com"));
    }

    [Fact]
    public async Task ViewingTickets_AfterLoginReplay_ReportsConnectionFailureInDutch()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk() : throw new HttpRequestException("down"));
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        var toolbox = new TicketToolbox(guard);
        var agent = new FakeAgent(onRun: message =>
        {
            if (message == "show tickets") toolbox.ListTickets();
            return Task.CompletedTask;
        });
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "show tickets");
        Assert.Equal("Je bent ingelogd als user@example.com.\nDe ticketdienst is momenteel niet bereikbaar. Probeer het later opnieuw.",
            await service.GetChatResponseAsync("session-1", "user@example.com"));
    }

    [Fact]
    public async Task OneShotLogin_StoresTheAccountAndConfirmsInDutch()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("ingelogd", reply);
        Assert.Empty(agent.Runs);
        Assert.Equal("""{"email":"user@example.com"}""", backend.Bodies.Single());
    }

    [Theory]
    [InlineData("  $LOGIN   User@Example.com  ")]
    [InlineData("$inloggen User@Example.com")]
    [InlineData("\t$Inloggen\tUser@Example.com\t")]
    public async Task Login_TrimsTheMessageAndAcceptsBothAliasesInAnyCase(string input)
    {
        var backend = new StubBackend(_ => LoginOk());
        var service = Service(new FakeAgent(), backend);

        var reply = await service.GetChatResponseAsync("session-1", input);

        Assert.Contains("ingelogd", reply);
        Assert.Equal("""{"email":"User@Example.com"}""", backend.Bodies.Single());
    }

    [Fact]
    public async Task BareLogin_PromptsForAnEmailAndAcceptsTheNextPlainEmailReply()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var prompt = await service.GetChatResponseAsync("session-1", "$login");
        var reply = await service.GetChatResponseAsync("session-1", " user@example.com ");

        Assert.Contains("e-mailadres", prompt);
        Assert.Contains("ingelogd", reply);
        Assert.Empty(agent.Runs);
        Assert.Equal("""{"email":"user@example.com"}""", backend.Bodies.Single());
    }

    [Fact]
    public async Task PromptedLogin_AcceptsAnEmailThatStartsWithADollarSign()
    {
        var backend = new StubBackend(_ => LoginOk());
        var service = Service(new FakeAgent(), backend);

        await service.GetChatResponseAsync("session-1", "$login");
        var reply = await service.GetChatResponseAsync("session-1", "$user@example.com");

        Assert.Contains("ingelogd", reply);
        Assert.Equal("""{"email":"$user@example.com"}""", backend.Bodies.Single());
    }

    [Fact]
    public async Task PromptedLogin_RePromptsOnAnInvalidEmailAndStaysAwaiting()
    {
        var backend = new StubBackend(body => body.Contains("good")
            ? LoginOk()
            : Json(HttpStatusCode.UnprocessableEntity, """{"title":"invalid-email"}"""));
        var service = Service(new FakeAgent(), backend);

        await service.GetChatResponseAsync("session-1", "$login");
        var invalid = await service.GetChatResponseAsync("session-1", "bad@example");
        var reply = await service.GetChatResponseAsync("session-1", "good@example.com");

        Assert.Contains("Ongeldig e-mailadres", invalid);
        Assert.Contains("e-mailadres", invalid);
        Assert.Contains("ingelogd", reply);
        Assert.Equal(2, backend.Bodies.Count);
    }

    [Fact]
    public async Task OneShotLogin_WithInvalidEmailRepliesInDutchAndLeavesTheSessionUnchanged()
    {
        var backend = new StubBackend(_ => Json(HttpStatusCode.UnprocessableEntity, """{"title":"invalid-email"}"""));
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", "$login nope");
        var next = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Contains("Ongeldig e-mailadres", reply);
        Assert.Single(agent.Runs);
        Assert.Equal("user@example.com", agent.Runs[0]);
        Assert.Single(backend.Bodies);
    }

    [Fact]
    public async Task PromptedLogin_IgnoresNonEmailTextWithoutCallingTheLlm()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var prompt = await service.GetChatResponseAsync("session-1", "$login");
        var reply = await service.GetChatResponseAsync("session-1", "not an email");
        var login = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Contains("e-mailadres", prompt);
        Assert.Contains("e-mailadres", reply);
        Assert.Contains("ingelogd", login);
        Assert.Empty(agent.Runs);
        Assert.Single(backend.Bodies);
    }

    [Fact]
    public async Task Login_ReportsAnUnreachableBackendInDutch()
    {
        var backend = new StubBackend(_ => throw new HttpRequestException("down"));
        var service = Service(new FakeAgent(), backend);

        var reply = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("niet bereikbaar", reply);
    }

    [Theory]
    [InlineData("$logout")]
    [InlineData("$uitloggen")]
    [InlineData("  $UitLoggen  ")]
    public async Task Logout_ConfirmsInDutchWithoutCallingTheBackendOrLlm(string command)
    {
        var backend = new StubBackend(_ => throw new InvalidOperationException("should not call backend"));
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", command);

        Assert.Contains("uitgelogd", reply);
        Assert.Empty(agent.Runs);
        Assert.Empty(backend.Bodies);
    }

    [Fact]
    public async Task Logout_GivesTheSameConfirmationWhenLoggedInAndClearsAwaitingState()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var loggedOut = await service.GetChatResponseAsync("session-1", "$logout");
        await service.GetChatResponseAsync("session-2", "$login user@example.com");
        var loggedIn = await service.GetChatResponseAsync("session-2", "$logout");

        await service.GetChatResponseAsync("session-3", "$login");
        await service.GetChatResponseAsync("session-3", "$logout");
        await service.GetChatResponseAsync("session-3", "user@example.com");

        Assert.Equal(loggedOut, loggedIn);
        Assert.Single(agent.Runs);
        Assert.Equal("user@example.com", agent.Runs[0]);
        Assert.Single(backend.Bodies);
    }

    [Theory]
    [InlineData("$cancel")]
    [InlineData("$annuleren")]
    [InlineData("  $ANNULEREN  ")]
    public async Task Cancel_ConfirmsInDutchWithoutCallingTheBackendOrLlm(string command)
    {
        var backend = new StubBackend(_ => throw new InvalidOperationException("should not call backend"));
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", command);

        Assert.Contains("geannuleerd", reply);
        Assert.Empty(agent.Runs);
        Assert.Empty(backend.Bodies);
    }

    [Fact]
    public async Task Cancel_ClearsTheAwaitingEmailState()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        await service.GetChatResponseAsync("session-1", "$login");
        var cancelled = await service.GetChatResponseAsync("session-1", "$cancel");
        await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Contains("geannuleerd", cancelled);
        Assert.Single(agent.Runs);
        Assert.Equal("user@example.com", agent.Runs[0]);
        Assert.Empty(backend.Bodies);
    }

    [Theory]
    [InlineData("$login a@b.be extra", "$login")]
    [InlineData("$inloggen a@b.be extra", "$login")]
    [InlineData("$logout now", "$logout")]
    [InlineData("$uitloggen now", "$logout")]
    [InlineData("$cancel now", "$cancel")]
    [InlineData("$annuleren now", "$cancel")]
    public async Task WrongArgumentCounts_ReplyWithADutchUsageErrorWithoutCallingTheBackendOrLlm(string input, string usageCommand)
    {
        var backend = new StubBackend(_ => throw new InvalidOperationException("should not call backend"));
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", input);

        Assert.Contains("Gebruik", reply);
        Assert.Contains(usageCommand, reply);
        Assert.Empty(agent.Runs);
        Assert.Empty(backend.Bodies);
    }

    [Fact]
    public async Task UnknownCommand_ListsTheKnownCommandsInDutchWithoutCallingTheBackendOrLlm()
    {
        var backend = new StubBackend(_ => throw new InvalidOperationException("should not call backend"));
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", "$buy a ticket");

        Assert.Contains("commando", reply);
        Assert.Contains("$login", reply);
        Assert.Contains("$logout", reply);
        Assert.Contains("$cancel", reply);
        Assert.Empty(agent.Runs);
        Assert.Empty(backend.Bodies);
    }

    [Fact]
    public async Task Sessions_DoNotShareAwaitingEmailState()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var service = Service(agent, backend);

        await service.GetChatResponseAsync("session-1", "$login");
        await service.GetChatResponseAsync("session-2", "hello");
        var reply = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Single(agent.Runs);
        Assert.Equal("hello", agent.Runs[0]);
        Assert.Contains("ingelogd", reply);
        Assert.Single(backend.Bodies);
    }

    [Fact]
    public async Task Sessions_DoNotSurviveAProcessRestart()
    {
        var backend = new StubBackend(_ => LoginOk());
        var agent = new FakeAgent();
        var firstProcess = Service(agent, backend);

        await firstProcess.GetChatResponseAsync("session-1", "$login");
        var secondProcess = Service(agent, backend);
        await secondProcess.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Single(agent.Runs);
        Assert.Equal("user@example.com", agent.Runs[0]);
        Assert.Empty(backend.Bodies);
    }

    [Fact]
    public async Task ConcurrentFirstMessages_CreateOnlyOneSession()
    {
        var agent = new FakeAgent(sessionDelayMs: 50);
        var service = Service(agent, new StubBackend(_ => LoginOk()));

        await Task.WhenAll(
            service.GetChatResponseAsync("session-1", "$logout"),
            service.GetChatResponseAsync("session-1", "$logout"));

        Assert.Equal(1, agent.SessionCreations);
    }

    [Fact]
    public async Task Logout_WaitsForAnInFlightLoginAndLeavesTheSessionLoggedOut()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var backend = new StubBackend(_ =>
        {
            started.Set();
            release.Wait();
            return LoginOk();
        });
        var service = Service(new FakeAgent(), backend);

        var login = Task.Run(() => service.GetChatResponseAsync("session-1", "$login user@example.com"));
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            var logout = service.GetChatResponseAsync("session-1", "$logout");

            Assert.False(logout.IsCompleted);
            release.Set();

            Assert.Contains("ingelogd", await login);
            Assert.Contains("uitgelogd", await logout);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task PlainMessages_AreTrimmedBeforeReachingTheLlm()
    {
        var agent = new FakeAgent();
        var service = Service(agent, new StubBackend(_ => LoginOk()));

        var reply = await service.GetChatResponseAsync("session-1", "  waar is de trein?  ");

        Assert.Equal("agent reply", reply);
        Assert.Equal("waar is de trein?", agent.Runs.Single());
    }

    [Fact]
    public async Task LoggedOutAccountBoundTool_PromptsForLoginAndReplaysWithBearerAfterLogin()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """{"ticket":"ok"}"""));
        var guard = Guard(backend);
        var agent = BuyTicketAgent(guard);
        var service = Service(agent, backend, guard);

        var prompt = await service.GetChatResponseAsync("session-1", "buy ticket");

        Assert.Contains("e-mailadres", prompt);
        Assert.DoesNotContain(backend.Requests, r => r.Path == "/api/tickets");

        var replay = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Equal("agent reply", replay);
        Assert.Contains(agent.Runs, r => r.Contains("""{"ticket":"ok"}"""));
        var ticketRequest = Assert.Single(backend.Requests, r => r.Path == "/api/tickets");
        Assert.Equal($"Bearer {AccountId}", ticketRequest.Authorization);
        Assert.Equal(BuyTicketArgs.GetRawText(), ticketRequest.Body);
    }

    [Fact]
    public async Task AfterReplay_ClearsPendingActionSoLaterMessagesDoNotRepeatIt()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """{"ticket":"ok"}"""));
        var guard = Guard(backend);
        var service = Service(BuyTicketAgent(guard), backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        await service.GetChatResponseAsync("session-1", "$login user@example.com");
        var next = await service.GetChatResponseAsync("session-1", "hello");

        Assert.Equal("agent reply", next);
        Assert.Equal(1, backend.Requests.Count(r => r.Path == "/api/tickets"));
    }

    [Theory]
    [InlineData("account-required")]
    [InlineData("unknown-account")]
    public async Task AccountBoundTool_On401ClearsAccountAndPromptsForEmail(string title)
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.Unauthorized, $$"""{"title":"{{title}}"}"""));
        var guard = Guard(backend);
        var service = Service(BuyTicketAgent(guard), backend, guard);

        await service.GetChatResponseAsync("session-1", "$login user@example.com");
        var prompt = await service.GetChatResponseAsync("session-1", "buy ticket");

        Assert.Contains("e-mailadres", prompt);
        Assert.Equal(1, backend.Requests.Count(r => r.Path == "/api/tickets"));

        await service.GetChatResponseAsync("session-1", "$cancel");
        var retry = await service.GetChatResponseAsync("session-1", "buy ticket");

        Assert.Contains("e-mailadres", retry);
        Assert.Equal(1, backend.Requests.Count(r => r.Path == "/api/tickets"));
    }

    [Theory]
    [InlineData("account-required")]
    [InlineData("unknown-account")]
    public async Task AccountBoundTool_On401SavesPendingActionAndReplaysAfterLogin(string title)
    {
        var ticketCalls = 0;
        var backend = new StubBackend((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/accounts/login")
                return LoginOk();
            ticketCalls++;
            return ticketCalls == 1
                ? Json(HttpStatusCode.Unauthorized, $$"""{"title":"{{title}}"}""")
                : Json(HttpStatusCode.OK, """{"ticket":"ok"}""");
        });
        var guard = Guard(backend);
        var agent = BuyTicketAgent(guard);
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "$login user@example.com");
        var prompt = await service.GetChatResponseAsync("session-1", "buy ticket");

        Assert.Contains("e-mailadres", prompt);

        var replay = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Equal("agent reply", replay);
        Assert.Contains(agent.Runs, r => r.Contains("""{"ticket":"ok"}"""));
        var ticketRequests = backend.Requests.Where(r => r.Path == "/api/tickets").ToList();
        Assert.Equal(2, ticketRequests.Count);
        Assert.All(ticketRequests, r => Assert.Equal($"Bearer {AccountId}", r.Authorization));
    }

    [Fact]
    public async Task Replay_FeedsBackendErrorsToTheAgentForADutchReply()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.InternalServerError, """{"title":"boom"}"""));
        var guard = Guard(backend);
        var agent = new FakeAgent(
            onRun: async message =>
            {
                if (message == "buy ticket")
                    await guard.CallAsync("testAccountAction", BuyTicketArgs);
            },
            reply: text => text.Contains("HTTP 500") ? "Er ging iets mis bij de actie." : "agent reply");
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var replay = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Equal("Er ging iets mis bij de actie.", replay);
        Assert.Contains(agent.Runs, r => r.Contains("HTTP 500"));
    }

    [Fact]
    public async Task ReplayConnectionFailure_ReportsUnknownOutcomeAndDoesNotReplayThePurchaseAgain()
    {
        var ticketCalls = 0;
        var backend = new StubBackend((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/accounts/login")
                return LoginOk();

            ticketCalls++;
            if (ticketCalls == 1)
                throw new HttpRequestException("down");
            return Json(HttpStatusCode.OK, """{"ticket":"ok"}""");
        });
        var guard = Guard(backend);
        var service = Service(BuyTicketAgent(guard), backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var failed = await service.GetChatResponseAsync("session-1", "$login user@example.com");
        var nextLogin = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("mogelijk", failed);
        Assert.Contains("mogelijk", nextLogin);
        Assert.Single(backend.Requests, r => r.Path == "/api/tickets");
    }

    [Fact]
    public async Task AfterReplayConnectionFailure_401OnNewActionSavesTheNewActionNotTheOldPurchase()
    {
        var otherArguments = JsonSerializer.SerializeToElement(new { from = "Gent", to = "Brugge" });
        var ticketCalls = 0;
        var backend = new StubBackend((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/accounts/login")
                return LoginOk();

            ticketCalls++;
            return ticketCalls switch
            {
                1 => throw new HttpRequestException("down"),
                2 => Json(HttpStatusCode.Unauthorized, """{"title":"unknown-account"}"""),
                _ => Json(HttpStatusCode.OK, """{"ticket":"ok"}""")
            };
        });
        var guard = Guard(backend);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "buy ticket")
                await guard.CallAsync("testAccountAction", BuyTicketArgs);
            if (message == "other")
                await guard.CallAsync("testAccountAction", otherArguments);
        });
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var failed = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("mogelijk", failed);

        var prompt = await service.GetChatResponseAsync("session-1", "other");
        Assert.Contains("e-mailadres", prompt);

        var replay = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Equal("agent reply", replay);
        var ticketRequests = backend.Requests.Where(r => r.Path == "/api/tickets").ToList();
        Assert.Equal(3, ticketRequests.Count);
        Assert.Equal(otherArguments.GetRawText(), ticketRequests[^1].Body);
    }

    [Fact]
    public async Task ReplaySummary_DisablesToolsAndCannotInvokeGuardedActionAgain()
    {
        var ticketCalls = 0;
        var backend = new StubBackend((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/accounts/login")
                return LoginOk();

            ticketCalls++;
            return Json(HttpStatusCode.OK, """{"ticket":"ok"}""");
        });
        var guard = Guard(backend);
        Exception? summaryToolError = null;
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "buy ticket")
                await guard.CallAsync("testAccountAction", BuyTicketArgs);
            else if (message.Contains("Vat het resultaat"))
            {
                try
                {
                    await guard.CallAsync("testAccountAction", BuyTicketArgs);
                }
                catch (Exception exception)
                {
                    summaryToolError = exception;
                }
            }
        });
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var replay = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Equal("agent reply", replay);
        Assert.Equal(1, ticketCalls);
        Assert.IsType<InvalidOperationException>(summaryToolError);
        var summaryOptions = Assert.IsType<ChatClientAgentRunOptions>(agent.RunOptions[^1]);
        Assert.Equal(ChatToolMode.None, summaryOptions.ChatOptions?.ToolMode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaySummarizationFailure_ReturnsDeterministicReplyWithTheBackendResult(bool timeout)
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.OK, """{"ticket":"ok"}"""));
        var guard = Guard(backend);
        var agent = new FakeAgent(
            onRun: async message =>
            {
                if (message == "buy ticket")
                    await guard.CallAsync("testAccountAction", BuyTicketArgs);
            },
            fail: text => text.Contains("Vat het resultaat")
                ? timeout ? new TaskCanceledException("timeout") : new HttpRequestException("openai down")
                : null);
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var replay = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("testAccountAction", replay);
        Assert.Contains("""{"ticket":"ok"}""", replay);
    }

    [Fact]
    public async Task RejectedReplay_WithSummaryFailure_ReportsFailureInBothSummaryAndFallback()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath == "/api/accounts/login"
            ? LoginOk()
            : Json(HttpStatusCode.BadRequest, """{"title":"insufficient-funds"}"""));
        var guard = Guard(backend);
        var agent = new FakeAgent(
            onRun: async message =>
            {
                if (message == "buy ticket")
                    await guard.CallAsync("testAccountAction", BuyTicketArgs);
            },
            fail: text => text.Contains("Vat het resultaat")
                ? new HttpRequestException("openai down")
                : null);
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var replay = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("testAccountAction", replay);
        Assert.Contains("mislukt", replay);
        Assert.DoesNotContain("al uitgevoerd", replay);
        Assert.Contains("HTTP 400", replay);
        Assert.Contains(agent.Runs, r => r.Contains("mislukt") && r.Contains("HTTP 400"));
    }

    [Fact]
    public async Task ReplayTimeout_ReportsUnknownOutcomeAndDoesNotReplayThePurchaseAgain()
    {
        var otherArguments = JsonSerializer.SerializeToElement(new { from = "Gent", to = "Brugge" });
        var ticketCalls = 0;
        var backend = new StubBackend((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/accounts/login")
                return LoginOk();

            ticketCalls++;
            if (ticketCalls == 1)
                throw new TaskCanceledException("timeout");
            return ticketCalls == 2
                ? Json(HttpStatusCode.Unauthorized, """{"title":"unknown-account"}""")
                : Json(HttpStatusCode.OK, """{"ticket":"new"}""");
        });
        var guard = Guard(backend);
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message == "buy ticket")
                await guard.CallAsync("testAccountAction", BuyTicketArgs);
            if (message == "other")
                await guard.CallAsync("testAccountAction", otherArguments);
        });
        var service = Service(agent, backend, guard);

        await service.GetChatResponseAsync("session-1", "buy ticket");
        var timedOut = await service.GetChatResponseAsync("session-1", "$login user@example.com");

        Assert.Contains("mogelijk", timedOut);
        Assert.Single(backend.Requests, r => r.Path == "/api/tickets");

        await service.GetChatResponseAsync("session-1", "other");
        var replay = await service.GetChatResponseAsync("session-1", "user@example.com");

        Assert.Equal("agent reply", replay);
        var ticketRequests = backend.Requests.Where(r => r.Path == "/api/tickets").ToList();
        Assert.Equal(3, ticketRequests.Count);
        Assert.Equal(otherArguments.GetRawText(), ticketRequests[^1].Body);
    }

    [Fact]
    public async Task UnguardedTimetableTools_StillWorkWhenLoggedOut()
    {
        var backend = new StubBackend((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/stations" => Json(HttpStatusCode.OK, "[]"),
            "/api/journeys" => Json(HttpStatusCode.OK, """{"total":0,"journeys":[]}"""),
            _ => throw new InvalidOperationException("unexpected backend call")
        });
        var timetable = new TimetableToolbox(
            new HttpClient(backend) { BaseAddress = new Uri("http://tickets") }, TimeProvider.System);
        string? stations = null;
        string? journeys = null;
        var agent = new FakeAgent(onRun: async message =>
        {
            if (message != "timetable")
                return;
            stations = await timetable.SearchStations("Gent");
            journeys = await timetable.FindJourneys("Lommel", "Antwerpen", "2026-12-21");
        });
        var service = Service(agent, backend);

        var reply = await service.GetChatResponseAsync("session-1", "timetable");

        Assert.Equal("agent reply", reply);
        Assert.Equal("[]", stations);
        Assert.Equal("""{"total":0,"journeys":[]}""", journeys);
    }

    private static AgentChatService Service(FakeAgent agent, StubBackend backend, AccountGuard? guard = null) =>
        new(agent,
            new AccountToolbox(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") }),
            guard ?? new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") }),
            new TimetableToolbox(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") }, TimeProvider.System));

    private static AccountGuard Guard(StubBackend backend)
    {
        var guard = new AccountGuard(new HttpClient(backend) { BaseAddress = new Uri("http://tickets") });
        guard.RegisterAccountTool("testAccountAction", arguments => new HttpRequestMessage(HttpMethod.Post, "api/tickets")
        {
            Content = new StringContent(arguments.GetRawText(), System.Text.Encoding.UTF8, "application/json")
        });
        return guard;
    }

    private static FakeAgent BuyTicketAgent(AccountGuard guard) =>
        new(onRun: async message =>
        {
            if (message == "buy ticket")
                await guard.CallAsync("testAccountAction", BuyTicketArgs);
        });

    private static HttpResponseMessage LoginOk() =>
        Json(HttpStatusCode.OK, $$"""{"accountId":"{{AccountId}}","email":"user@example.com"}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class StubBackend : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

        public StubBackend(Func<string, HttpResponseMessage> respond)
            : this((_, body) => respond(body))
        {
        }

        public StubBackend(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<string> Bodies { get; } = [];
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!.AbsolutePath,
                request.Headers.Authorization?.ToString(),
                body));
            return _respond(request, body);
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, string Path, string? Authorization, string Body);

    private sealed class FakeAgent(int sessionDelayMs = 0, Func<string, Task>? onRun = null, Func<string, string>? reply = null, Func<string, Exception?>? fail = null) : AIAgent
    {
        private int _sessionCreations;

        public List<string> Runs { get; } = [];
        public List<AgentRunOptions?> RunOptions { get; } = [];
        public int SessionCreations => _sessionCreations;

        protected override async ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sessionCreations);
            if (sessionDelayMs > 0)
                await Task.Delay(sessionDelayMs, cancellationToken);
            return new FakeSession();
        }

        protected override async Task<AgentResponse> RunCoreAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var text = string.Concat(messages.SelectMany(m => m.Contents.OfType<TextContent>()).Select(t => t.Text));
            Runs.Add(text);
            RunOptions.Add(options);
            if (onRun is not null)
                await onRun(text);
            if (fail?.Invoke(text) is { } exception)
                throw exception;
            return new AgentResponse(new ChatMessage(ChatRole.Assistant, reply?.Invoke(text) ?? "agent reply"));
        }

        protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
            AgentSession session,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
            JsonElement serializedSession,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSession : AgentSession
    {
    }
}
