using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using TicketServiceBot.API;
using TicketServiceBot.API.Controllers;
using TicketServiceBot.Core;
using TicketServiceBot.Core.Conversation;

namespace TicketServiceBot.Tests;

public class ChatCardContractTests
{
    private static string ReferenceTickets(int count) => JsonSerializer.Serialize(Enumerable.Range(1, count).Select(i => new
    {
        id = new Guid(i, 0, 0, new byte[8]), from = "Lommel", to = "Mol", date = "2026-12-21", revision = 0
    }));

    [Fact]
    public async Task TicketList_OnlyDisplayedPagesCanBeReferenced()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: ReferenceTickets(12));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        Assert.Contains("Kies een getoond ticket", await PostAsync(client, "Change ticket 11 to 2026-12-28"));
        await PostAsync(client, "volgende tickets");
        Assert.Contains(new Guid(11, 0, 0, new byte[8]).ToString(), await PostAsync(client, "Change ticket 11 to 2026-12-28"));
    }

    [Theory]
    [InlineData("$logout")]
    [InlineData("$login other@example.com")]
    public async Task TicketList_AccountChangeInvalidatesReferences(string command)
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: ReferenceTickets(2));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        await PostAsync(client, command);
        Assert.Contains("Kies een getoond ticket", await PostAsync(client, "Change ticket 2 to 2026-12-28"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"id":"00000002-0000-0000-0000-000000000000","from":"Lommel","to":"Mol","date":"2026-12-21","revision":1}]""")]
    public async Task TicketList_ChangedOrMissingTicketRequiresRefresh(string updated)
    {
        var current = ReferenceTickets(2);
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), currentTickets: () => current);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        current = updated;
        var reply = await PostAsync(client, "Change ticket 2 to 2026-12-28");
        Assert.Contains("opnieuw op", reply);
        Assert.DoesNotContain("Bevestigen", reply);
    }

    [Fact]
    public async Task TicketList_ReferenceWithoutDateKeepsSelection()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: ReferenceTickets(2));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        Assert.Contains("nieuwe datum", await PostAsync(client, "Change ticket 2"));
        var preview = await PostAsync(client, "2026-12-28");
        var rows = ReadCardLines(preview);
        Assert.Equal("Ticket wijzigen", rows[0]);
        Assert.Contains($"Ticket-ID: {new Guid(2, 0, 0, new byte[8])}", rows);
        Assert.Contains("Huidige reisdatum: 2026-12-21", rows);
        Assert.Contains("Nieuwe reisdatum: 2026-12-28", rows);
        Assert.Equal("Bevestigen? (ja/nee)", rows[^1]);
    }

    [Fact]
    public async Task TicketList_ChangingTicketWhileAwaitingDateRequiresRefresh()
    {
        var current = ReferenceTickets(2);
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), currentTickets: () => current);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        await PostAsync(client, "Change ticket 2");
        current = "[]";
        var reply = await PostAsync(client, "2026-12-28");
        Assert.Contains("opnieuw op", reply);
        Assert.DoesNotContain("Bevestigen", reply);
    }

    [Theory]
    [InlineData("Mijn tickets")]
    [InlineData("Show tickets")]
    [InlineData("Toon mijn treinkaartjes")]
    public async Task TicketList_NewRequestWhileAwaitingDateInvalidatesPreviousReferences(string request)
    {
        var current = ReferenceTickets(2);
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), currentTickets: () => current);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        await PostAsync(client, "Change ticket 2");
        current = ReferenceTickets(1);
        Assert.Contains("Ticket 1", await PostAsync(client, request));
        Assert.Contains("Kies een getoond ticket", await PostAsync(client, "Change ticket 2 to 2026-12-28"));
    }

    [Fact]
    public async Task TicketList_NextPageWhileAwaitingDateKeepsSelection()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: ReferenceTickets(12));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        await PostAsync(client, "Change ticket 2");
        Assert.Contains("Ticket 11", await PostAsync(client, "volgende tickets"));
        var reply = await PostAsync(client, "2026-12-28");
        Assert.Contains(new Guid(2, 0, 0, new byte[8]).ToString(), reply);
        Assert.Contains("Bevestigen", reply);
    }

    [Fact]
    public async Task TicketList_PagesKeepOriginalOrderingWhenBackendChanges()
    {
        var current = ReferenceTickets(12);
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), currentTickets: () => current);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");
        current = ReferenceTickets(10);
        var second = await PostAsync(client, "volgende tickets");
        Assert.Contains(new Guid(11, 0, 0, new byte[8]).ToString(), second);
        Assert.Contains("opnieuw op", await PostAsync(client, "Change ticket 11 to 2026-12-28"));
    }

    [Fact]
    public async Task TicketList_ReferenceStartsChangeWithConfirmation()
    {
        var tickets = """
            [{"id":"00000001-0000-0000-0000-000000000000","from":"Lommel","to":"Mol","date":"2026-12-21","revision":0},
             {"id":"00000002-0000-0000-0000-000000000000","from":"Mol","to":"Gent","date":"2026-12-22","revision":0}]
            """;
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "Mijn tickets");

        var reply = await PostAsync(client, "Change ticket 2 to 2026-12-28");

        Assert.Contains("00000002-0000-0000-0000-000000000000", reply);
        Assert.Contains("2026-12-22", reply);
        Assert.Contains("2026-12-28", reply);
        Assert.Contains("Bevestigen", reply);
    }

    [Fact]
    public async Task TicketList_ReturnsCardWithTicketDetails()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var lines = ReadCardLines(await PostAsync(client, "Mijn tickets"));

        Assert.Contains(lines, line => line.Contains("019b3f2a-1111-7000-8000-000000000099"));
        Assert.Contains("Lommel → Mol", lines);
        Assert.Contains("Reisdatum: 21/12/2026", lines);
    }

    [Fact]
    public async Task TicketList_CardUsesPreviewLayout()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        using var card = JsonDocument.Parse(await PostAsync(client, "Mijn tickets"));
        var body = card.RootElement.GetProperty("body").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Je tickets", "Ticket 1", "Ticket-ID: 019b3f2a-1111-7000-8000-000000000099",
            "Lommel → Mol", "Reisdatum: 21/12/2026" },
            body.Select(item => item.GetProperty("text").GetString()));
        Assert.Equal("Large", body[0].GetProperty("size").GetString());
        Assert.Equal("Bolder", body[1].GetProperty("weight").GetString());
        Assert.True(body[1].GetProperty("separator").GetBoolean());
        Assert.Equal("small", body[3].GetProperty("spacing").GetString());
        Assert.Equal("small", body[4].GetProperty("spacing").GetString());
    }

    [Fact]
    public async Task TicketList_NextPagesShowEveryTicketOnce()
    {
        var ids = Enumerable.Range(1, 25).Select(i => new Guid(i, 0, 0, new byte[8]).ToString()).ToArray();
        var tickets = JsonSerializer.Serialize(ids.Reverse().Select(id => new
            { id, from = "Lommel", to = "Mol", date = "2026-12-21" }));
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        var first = await PostAsync(client, "Mijn tickets");
        Assert.Contains("volgende tickets", first);
        var second = await PostAsync(client, "volgende tickets");
        var third = await PostAsync(client, "volgende tickets");
        var all = first + second + third;
        Assert.Contains("Ticket 1", first);
        Assert.Contains("Ticket 11", second);
        Assert.Contains("Ticket 21", third);
        Assert.All(ids, id => Assert.Equal(1, all.Split(id).Length - 1));
        Assert.DoesNotContain("volgende tickets", third);
    }

    [Fact]
    public async Task TicketList_CardTooLargeFallsBackToTextAndKeepsNextPage()
    {
        var station = new string('é', 7000);
        var tickets = JsonSerializer.Serialize(new[]
        {
            new { id = new Guid(1, 0, 0, new byte[8]), from = station, to = "Mol", date = "2026-12-21" },
            new { id = new Guid(2, 0, 0, new byte[8]), from = "Lommel", to = "Mol", date = "2026-12-21" }
        });
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var first = await PostAsync(client, "Mijn tickets");

        Assert.StartsWith("Je tickets:", first);
        Assert.Contains(new Guid(1, 0, 0, new byte[8]).ToString(), first);
        Assert.Contains(station + " → Mol op 21/12/2026", first);
        Assert.Contains("volgende tickets", first);
        Assert.Contains(new Guid(2, 0, 0, new byte[8]).ToString(), await PostAsync(client, "volgende tickets"));
    }

    [Fact]
    public async Task TicketList_OversizedTicketDoesNotBlockLaterTickets()
    {
        var tickets = JsonSerializer.Serialize(new[]
        {
            new { id = new Guid(1, 0, 0, new byte[8]), from = new string('x', 42000), to = "Mol", date = "2026-12-21" },
            new { id = new Guid(2, 0, 0, new byte[8]), from = "Lommel", to = "Mol", date = "2026-12-21" }
        });
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var first = await PostAsync(client, "Mijn tickets");
        Assert.Contains("volgende tickets", first);
        Assert.Contains(new Guid(2, 0, 0, new byte[8]).ToString(), await PostAsync(client, "volgende tickets"));
    }

    [Fact]
    public async Task Purchase_ConfirmedReceiptReturnsCard()
    {
        using var model = new ScriptedModel(listTickets: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        var proposalReply = await PostAsync(client, PurchaseAndTickets);
        var proposal = ReadCardLines(proposalReply);
        using var proposalCard = JsonDocument.Parse(proposalReply);
        var ticketRow = proposalCard.RootElement.GetProperty("body")[1];
        Assert.Equal("TextBlock", ticketRow.GetProperty("type").GetString());
        Assert.Equal("Large", ticketRow.GetProperty("size").GetString());
        Assert.True(ticketRow.GetProperty("separator").GetBoolean());
        Assert.Equal("Er is geen ticket gekocht.", proposal[0]);
        Assert.Equal("Dagticket", proposal[1]);
        Assert.Equal("Lommel → Oostende", proposal[2]);
        Assert.Equal("Reisdatum: 21/12/2026", proposal[3]);
        Assert.Equal("Wil je dit dagticket kopen?", proposal[^1]);

        var lines = ReadCardLines(await PostAsync(client, "Bevestig aankoop"));

        Assert.Equal(new[] { "Aankoopbewijs", "Dagticket", "Ticket-ID: ticket-1",
            "Lommel → Oostende", "Reisdatum: 21/12/2026" }, lines);
        Assert.Single(purchases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TicketList_PlainTextPreferenceSurvivesLogin(bool replay)
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (!replay)
            await PostAsync(client, "$login user@example.com");
        var reply = await PostAsync(client, "Mijn tickets in gewone tekst.");
        if (replay)
        {
            Assert.Contains("e-mailadres", reply);
            reply = await PostAsync(client, "user@example.com");
        }
        Assert.StartsWith("Je tickets:", reply);
        Assert.Contains("Ticket 1", reply);
        Assert.Contains("019b3f2a-1111-7000-8000-000000000099: Lommel → Mol op 21/12/2026", reply);
    }

    [Fact]
    public async Task TicketList_EmptyResultIsPlainText()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: "[]");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal("Je hebt geen tickets.", await PostAsync(client, "Mijn tickets"));
    }

    [Fact]
    public async Task TicketList_LogoutClearsPagination()
    {
        var tickets = JsonSerializer.Serialize(Enumerable.Range(1, 12).Select(i => new
        {
            id = new Guid(i, 0, 0, new byte[8]), from = "Lommel", to = "Mol", date = "2026-12-21"
        }));
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("volgende tickets", await PostAsync(client, "Mijn tickets"));
        await PostAsync(client, "$logout");

        var reply = await PostAsync(client, "volgende tickets");
        Assert.DoesNotContain(new Guid(11, 0, 0, new byte[8]).ToString(), reply);
    }

    [Fact]
    public async Task TicketList_AccountSwitchDoesNotExposePreviousAccountTickets()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("019b3f2a-1111-7000-8000-000000000099", await PostAsync(client, "Mijn tickets"));
        await PostAsync(client, "$login other@example.com");

        Assert.Equal("Je hebt geen tickets.", await PostAsync(client, "Mijn tickets"));
        Assert.False(model.SawTicketDetails);
    }

    [Fact]
    public async Task Purchase_PlainTextReceiptSurvivesClearAndRetry()
    {
        using var model = new ScriptedModel(listTickets: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases,
            purchaseFailures: [HttpStatusCode.InternalServerError], environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, PurchaseAndTickets + " In gewone tekst.");
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));
        Assert.Equal("Je chatsessie is gewist.", await PostAsync(client, "$clear"));
        await PostAsync(client, "$login user@example.com");

        var receipt = await PostAsync(client, "$retry");

        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.", receipt);
        Assert.Equal(2, purchases.Count);
        Assert.Equal(purchases[0], purchases[1]);
    }

    [Fact]
    public async Task Purchase_PlainTextReceiptSurvivesLogin()
    {
        using var model = new ScriptedModel(listTickets: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, PurchaseAndTickets + " In gewone tekst.");
        Assert.Contains("e-mailadres", await PostAsync(client, "Bevestig aankoop"));
        Assert.StartsWith("Je bent ingelogd.", await PostAsync(client, "user@example.com"));
        Assert.Empty(purchases);

        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            await PostAsync(client, "Bevestig aankoop"));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Purchase_PlainTextRequestReturnsPlainTextReceipt()
    {
        using var model = new ScriptedModel(listTickets: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, PurchaseAndTickets + " In gewone tekst."));

        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            await PostAsync(client, "Bevestig aankoop"));
        Assert.Single(purchases);
    }

    private const string Journeys = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T12:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]},
          {"date":"2026-12-21","changes":1,"legs":[
            {"from":"Lommel","to":"Antwerpen-Centraal","trainNumber":"2","departure":"2026-12-21T09:00:00","arrival":"2026-12-21T10:00:00","stationNames":["Lommel","Mol","Antwerpen-Centraal"],"isBus":false,"gtfsTripId":"T2","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3},
            {"from":"Antwerpen-Centraal","to":"Oostende","trainNumber":"3","departure":"2026-12-21T10:10:00","arrival":"2026-12-21T13:00:00","stationNames":["Antwerpen-Centraal","Brugge","Oostende"],"isBus":true,"gtfsTripId":"T3","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string RefreshedJourneys = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":1,"legs":[
            {"from":"Lommel","to":"Antwerpen-Centraal","trainNumber":"2","departure":"2026-12-21T09:00:00","arrival":"2026-12-21T10:00:00","stationNames":["Lommel","Mol","Antwerpen-Centraal"],"isBus":false,"gtfsTripId":"T2","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3},
            {"from":"Antwerpen-Centraal","to":"Oostende","trainNumber":"3","departure":"2026-12-21T10:10:00","arrival":"2026-12-21T13:00:00","stationNames":["Antwerpen-Centraal","Brugge","Oostende"],"isBus":true,"gtfsTripId":"T3","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]},
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T10:00:00","arrival":"2026-12-21T14:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string UpdatedJourneysWithoutSecond = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T12:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]},
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"4","departure":"2026-12-21T09:30:00","arrival":"2026-12-21T13:30:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T4","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string ConsecutiveOccurrences = """
        {"total":2,"journeys":[
          {"date":"2026-12-22","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"410","departure":"2026-12-22T01:00:00","arrival":"2026-12-22T05:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T410","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]},
          {"date":"2026-12-22","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"410","departure":"2026-12-23T01:00:00","arrival":"2026-12-23T05:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T410","serviceDate":"2026-12-22","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string ConsecutiveOccurrencesWithoutSecond = """
        {"total":1,"journeys":[
          {"date":"2026-12-22","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"410","departure":"2026-12-22T01:00:00","arrival":"2026-12-22T05:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T410","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string RepeatedBoardings = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"410","departure":"2026-12-21T01:00:00","arrival":"2026-12-21T05:00:00","stationNames":["Lommel","Mol","Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T410","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":5}]},
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"410","departure":"2026-12-21T02:00:00","arrival":"2026-12-21T05:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T410","serviceDate":"2026-12-21","boardingStopSequence":3,"alightingStopSequence":5}]}
        ]}
        """;

    private const string ModelCard = "  {\"type\":\"AdaptiveCard\",\"version\":\"1.0\",\"body\":[]}";
    private const string CombinedRequest = "Toon de tweede reis en geef ook de eerste vertrektijd.";
    private const string JourneyAndTickets = "Toon de tweede reis en toon ook mijn tickets.";
    private const string DeparturesAndTickets = "Toon vertrektijden en mijn tickets.";
    private const string StationQuestion = "Welke trein vertrekt uit Brussel naar Mol?";
    private const string StationClarification = "Bedoel je Brussel-Centraal of Brussel-Noord?";
    private const string IndirectAmbiguousPurchase = "Ik wil een dagticket kopen van Lommel naar Brussel op maandag.";
    private const string AmbiguousTimePurchase = "Koop een dagticket van Lommel naar Oostende op 21 december 2026 om 08:00.";
    private const string ClarifiedDeparture = "om 08:00 te vertrekken";
    private const string ChosenStation = "Brussel-Noord";
    private const string PurchaseDateCorrection = "Toch op 22 december 2026.";
    private const string UnspecifiedPurchaseDateChange = "Een andere dag graag.";
    private const string UnrelatedTimetable = "Toon de treinen van Lommel naar Oostende op 23 december 2026.";
    private const string StationDetailsQuestion = "Toon het station in Antwerpen.";
    private const string ExactStationDetailsQuestion = "Toon Antwerpen-Luchtbal.";
    private const string PurchaseAndTickets = "Koop een dagticket van Lommel naar Oostende op 21 december 2026. Toon ook mijn tickets.";
    private const string TicketListTooLarge = "De ticketlijst past niet in dit antwoord. Vraag je tickets afzonderlijk op.";
    private const string TicketTooLarge = "Dit ticket is te groot om te tonen. Neem contact op met de ticketdienst.";
    private const string DepartureAnswer = "De eerste trein vertrekt om 08:00.";
    private const string FilteredBrowse = "Lijst van reizen van Lommel naar Oostende na 08:00.";
    private const string PickSecond = "Toon de tweede reis.";
    private const string CardRequest = "Toon de gegevens nog eens maar dan in adaptive cards.";
    private const string PurchaseWithSelection = "Koop een dagticket en geef het traject van reis 2.";
    private const string ConditionalPurchase = "Buy a day ticket from Lommel to Oostende on 21 December 2026 provided I give the go-ahead";
    private const string IndirectPurchase = "Could you buy a day ticket from Lommel to Oostende on 21 December 2026 after 08:00?";
    private const string FreshDepartureRequest = "Toon de eerste reis volgens de nieuwste dienstregeling.";
    private const string Clarification = "Welke vertrektijden bedoel je?";
    private const string CardExpired = "Deze kaart is verlopen. Zoek de vertrektijden opnieuw.";
    private const string SelectionUnverified = "Ik kan de gekozen reis niet verifiëren.";
    private const string NoDepartures = "Ik kon de gekozen reis niet bevestigen omdat de bijgewerkte zoekopdracht geen passende vertrektijden opleverde.";
    private const string SelectionUnconfirmed = "Ik kon de gekozen reis niet bevestigen op basis van de bijgewerkte vertrektijden.";

    [Theory]
    [InlineData("{}", "SessionId", "Een sessie-ID is verplicht.", "Message", "Een bericht is verplicht.")]
    [InlineData("", "", "Een aanvraagtekst is verplicht.", "request", "De aanvraag is verplicht.")]
    [InlineData("{", "$", "De aanvraag bevat ongeldige JSON.", "request", "De aanvraag is verplicht.")]
    [InlineData("""{"sessionId":"probe","message":42}""", "$.message", "De aanvraag bevat ongeldige JSON.", "request", "De aanvraag is verplicht.")]
    public async Task InvalidChatRequest_ReturnsDutchValidationProblem(
        string body, string key, string message, string secondKey, string secondMessage)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.PostAsync("/api/chat", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("De aanvraag bevat één of meer validatiefouten.", problem.RootElement.GetProperty("title").GetString());
        var errors = problem.RootElement.GetProperty("errors");
        Assert.Equal(2, errors.EnumerateObject().Count());
        Assert.Equal(message, Assert.Single(errors.GetProperty(key).EnumerateArray()).GetString());
        Assert.Equal(secondMessage, Assert.Single(errors.GetProperty(secondKey).EnumerateArray()).GetString());
    }

    [Fact]
    public async Task EnglishGreeting_UsesDutchModelInstructionsAndReturnsTheDutchReply()
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Hallo!", await PostAsync(client, "Hello"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "Ticket gewijzigd:")]
    [InlineData(HttpStatusCode.Conflict,
        "Het ticket of de dienstregeling is mogelijk gewijzigd. Er is geen wijziging bevestigd; begin opnieuw.")]
    public async Task EnglishTicketChange_ReturnsDutchApplicationReplies(HttpStatusCode status, string outcome)
    {
        const string tickets = """
            [{"id":"019b3f2a-1111-7000-8000-000000000099","from":"Lommel","to":"Mol","date":"2026-12-21","revision":0}]
            """;
        using var model = new ScriptedModel(changeTicket: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets, ticketChangeStatus: status);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Geef je e-mailadres op om in te loggen.", await PostAsync(client, "Change my ticket"));
        Assert.StartsWith("Kies een ticket op nummer:", await PostAsync(client, "user@example.com"));
        var preview = ReadCardLines(await PostAsync(client, "1"));
        Assert.Contains("Huidige reisdatum: 2026-12-21", preview);
        Assert.Contains("Nieuwe reisdatum: 2026-12-28", preview);
        Assert.Equal("Bevestigen? (ja/nee)", preview[^1]);
        Assert.Equal("Antwoord met ja of nee.", await PostAsync(client, "Please continue"));
        var result = await PostAsync(client, "yes");
        if (status == HttpStatusCode.OK)
            Assert.Equal("Ticket gewijzigd", ReadCardLines(result)[0]);
        else
            Assert.StartsWith(outcome, result);
    }

    [Theory]
    [InlineData("$logout")]
    [InlineData("$login other@example.com")]
    public async Task TicketChange_SelectionNeverEntersModelHistory(string accountChange)
    {
        const string ticketId = "019b3f2a-1111-7000-8000-000000000099";
        var tickets = $$"""[{"id":"{{ticketId}}","from":"Lommel","to":"Mol","date":"2026-12-21","revision":0}]""";
        using var model = new ScriptedModel(changeTicket: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains(ticketId, await PostAsync(client, "Change my ticket"));
        Assert.False(model.SawTicketDetails);
        await PostAsync(client, accountChange);
        await PostAsync(client, "Hallo");
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData("$logout")]
    [InlineData("$login other@example.com")]
    public async Task TicketChange_FailedModelTurnDoesNotLeakSelection(string accountChange)
    {
        const string ticketId = "019b3f2a-1111-7000-8000-000000000099";
        var tickets = $$"""[{"id":"{{ticketId}}","from":"Lommel","to":"Mol","date":"2026-12-21","revision":0}]""";
        using var model = new ScriptedModel(changeTicket: true, failChangeTurn: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        using var failed = await client.PostAsJsonAsync("/api/chat", new { sessionId = "traveller", message = "Change my ticket" });
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        await PostAsync(client, accountChange);
        Assert.DoesNotContain(ticketId, await PostAsync(client, "Hallo"));
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TicketChange_FilterCanBeCorrectedAndEveryPageIsSelectable(bool loginReplay)
    {
        var tickets = JsonSerializer.Serialize(Enumerable.Range(0, 701).Select(index => new
        {
            id = new Guid(index + 1, 0, 0, new byte[8]),
            from = "Lommel",
            to = "Mol",
            date = index == 0 ? "2026-12-20" : "2026-12-21",
            revision = 0
        }));
        using var model = new ScriptedModel(changeTicket: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (!loginReplay)
            await PostAsync(client, "$login user@example.com");
        var initial = await PostAsync(client, "Change my ticket");
        if (loginReplay)
            initial = await PostAsync(client, "user@example.com");
        Assert.InRange(Encoding.Unicode.GetByteCount(initial), 1, 80 * 1024);
        var firstDate = await PostAsync(client, "2026-12-20");
        Assert.Contains("2026-12-20", firstDate);
        var firstPage = await PostAsync(client, "2026-12-21");
        Assert.Contains("niet getoond", firstPage);
        Assert.InRange(Encoding.Unicode.GetByteCount(firstPage), 1, 80 * 1024);
        var secondPage = await PostAsync(client, "volgende");
        Assert.InRange(Encoding.Unicode.GetByteCount(secondPage), 1, 80 * 1024);
        Assert.Contains("Kies een getoond ticket", await PostAsync(client, "1"));
        var lastId = new Guid(701, 0, 0, new byte[8]).ToString();
        Assert.Contains(lastId, secondPage);
        var preview = await PostAsync(client, "700");
        Assert.Contains(lastId, preview);
        Assert.Contains("2026-12-28", preview);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TicketChange_BoundsSelectionAndRejectsHiddenNumbers(bool loginReplay, bool oversized)
    {
        var length = "Kies een ticket op nummer:".Length;
        var count = 0;
        while (true)
        {
            var row = $"\n{count + 1}. {Guid.Empty}: Lommel → Mol op 2026-12-21";
            if (length + row.Length > 80 * 1024 / sizeof(char))
                break;
            length += row.Length;
            count++;
        }
        if (oversized)
            count++;
        var tickets = JsonSerializer.Serialize(Enumerable.Range(0, count).Select(index => new
        {
            id = new Guid(index + 1, 0, 0, new byte[8]),
            from = "Lommel",
            to = "Mol",
            date = index == 0 ? "2026-12-20" : "2026-12-21",
            revision = 0
        }));
        using var model = new ScriptedModel(changeTicket: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (!loginReplay)
            await PostAsync(client, "$login user@example.com");
        var reply = await PostAsync(client, "Change my ticket");
        if (loginReplay)
            reply = await PostAsync(client, "user@example.com");
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        if (oversized)
        {
            Assert.Contains("niet getoond", reply);
            Assert.Contains("Kies een getoond ticket", await PostAsync(client, count.ToString()));
            var filtered = await PostAsync(client, "2026-12-20");
            Assert.DoesNotContain("niet getoond", filtered);
            Assert.Contains("2026-12-20", filtered);
        }
        else
            Assert.DoesNotContain("niet getoond", reply);
    }

    [Theory]
    [InlineData("$logout")]
    [InlineData("$login other@example.com")]
    public async Task TicketList_IsDisplayedButNeverEntersModelHistory(string accountChange)
    {
        const string ticketId = "019b3f2a-1111-7000-8000-000000000099";
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, "$login user@example.com");
        Assert.Contains(ticketId, await PostAsync(client, "Mijn tickets"));
        Assert.False(model.SawTicketDetails);
        await PostAsync(client, accountChange);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task JourneyAndTickets_PreservesJourneyAndKeepsTicketsOutOfModelHistory(bool textOnly, bool oversized)
    {
        const string ticketId = "019b3f2a-1111-7000-8000-000000000099";
        using var model = new ScriptedModel(listTickets: true);
        var tickets = oversized
            ? $$"""[{"id":"{{ticketId}}","from":"{{new string('x', 42000)}}","to":"Mol","date":"2026-12-21"}]"""
            : null;
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, JourneyAndTickets + (textOnly ? " In gewone tekst." : ""));

        Assert.Contains("Trein 2", textOnly || oversized ? reply : string.Join("\n", ReadCardLines(reply)));
        Assert.Contains(oversized ? TicketTooLarge : ticketId,
            textOnly || oversized ? reply : string.Join("\n", ReadCardLines(reply)));
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.False(model.SawTicketDetails);
    }

    [Fact]
    public async Task JourneyAndTickets_WhenLoggedOut_ShowsJourneyAndReplaysTicketsAfterLogin()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, JourneyAndTickets);
        Assert.Contains("Trein 2", reply);
        Assert.Contains("e-mailadres", reply);
        Assert.False(reply.TrimStart().StartsWith("{"));
        Assert.Contains("019b3f2a-1111-7000-8000-000000000099", await PostAsync(client, "user@example.com"));
        await PostAsync(client, "Hallo");
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeparturesAndTickets_PreservesDeparturesAndHandlesOversizedList(bool oversized)
    {
        using var model = new ScriptedModel(selectJourney: false, listTickets: true);
        var tickets = oversized
            ? $$"""[{"id":"019b3f2a-1111-7000-8000-000000000099","from":"{{new string('x', 42000)}}","to":"Mol","date":"2026-12-21"}]"""
            : null;
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var response = await PostAsync(client, DeparturesAndTickets);
        var lines = oversized ? response.Split('\n') : ReadCardLines(response);
        Assert.Contains("Vertrektijden", lines);
        Assert.Contains(lines, line => line.Contains(oversized ? TicketTooLarge : "019b3f2a-1111-7000-8000-000000000099"));
        Assert.InRange(Encoding.Unicode.GetByteCount(response), 1, 80 * 1024);
        await PostAsync(client, "Hallo");
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlainTextDeparturesAndTickets_ShowsBothWithoutExposingTicketsToModel(bool oversized)
    {
        using var model = new ScriptedModel(selectJourney: false, listTickets: true);
        var tickets = oversized
            ? $$"""[{"id":"019b3f2a-1111-7000-8000-000000000099","from":"{{new string('x', 42000)}}","to":"Mol","date":"2026-12-21"}]"""
            : null;
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, DeparturesAndTickets + " In gewone tekst.");

        Assert.Contains(DepartureAnswer, reply);
        Assert.Contains(oversized ? TicketTooLarge : "019b3f2a-1111-7000-8000-000000000099", reply);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        await PostAsync(client, "Hallo");
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1800)]
    public async Task BlankJourneyResponse_StillBoundsTicketList(int count)
    {
        var tickets = JsonSerializer.Serialize(Enumerable.Range(0, count).Select(_ => new
        {
            id = Guid.NewGuid(),
            from = "Lommel",
            to = "Mol",
            date = "2026-12-21"
        }));
        using var model = new ScriptedModel(selectJourney: false, listTickets: true, blankTicketJourneyReply: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, DeparturesAndTickets + " In gewone tekst.");

        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        var lines = reply.Split('\n');
        var shown = lines.Count(line => line.StartsWith("- "));
        Assert.Equal(10, shown);
        Assert.Contains($"{count - shown} tickets over", lines[^1]);
        Assert.Contains("volgende tickets", lines[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StationClarificationAndTickets_PreservesQuestionAndRespectsBudget(bool oversized)
    {
        using var model = new ScriptedModel(listTickets: true);
        var tickets = oversized
            ? $$"""[{"id":"019b3f2a-1111-7000-8000-000000000099","from":"{{new string('x', 42000)}}","to":"Mol","date":"2026-12-21"}]"""
            : null;
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Equal(StationClarification, await PostAsync(client, StationQuestion, "control"));

        var reply = await PostAsync(client, StationQuestion + " Toon ook mijn tickets.");

        Assert.Contains(StationClarification, reply);
        Assert.Contains(oversized ? TicketTooLarge : "019b3f2a-1111-7000-8000-000000000099", reply);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        await PostAsync(client, "Hallo");
        Assert.False(model.SawTicketDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneTicketList_TruncatesAtWholeRowsAndReportsCount(bool replay)
    {
        var tickets = JsonSerializer.Serialize(Enumerable.Range(0, 1800).Select(index => new
        {
            id = Guid.NewGuid(),
            from = "Lommel",
            to = "Mol",
            date = "2026-12-21"
        }));
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (!replay)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Mijn tickets");
        if (replay)
            reply = await PostAsync(client, "user@example.com");
        var lines = ReadCardLines(reply);
        var rows = lines.Skip(1).SkipLast(1).ToArray();
        Assert.Equal(40, rows.Length);
        for (var index = 0; index < rows.Length; index += 4)
        {
            Assert.Equal($"Ticket {index / 4 + 1}", rows[index]);
            Assert.Matches(@"^Ticket-ID: [0-9a-f-]{36}$", rows[index + 1]);
            Assert.Equal("Lommel → Mol", rows[index + 2]);
            Assert.Equal("Reisdatum: 21/12/2026", rows[index + 3]);
        }
        Assert.Contains($"{1800 - rows.Length / 4} tickets over", lines[^1]);
        Assert.Contains("volgende tickets", lines[^1]);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 1)]
    public async Task StandaloneTicketList_RespectsBudgetOnDirectAndLoginReplay(bool replay, int offset)
    {
        const string id = "019b3f2a-1111-7000-8000-000000000099";
        const int budget = 80 * 1024 / sizeof(char);
        var template = $"Je tickets:\n- Ticket 1: {id}:  → Mol op 21/12/2026";
        var from = new string('x', budget + offset - template.Length);
        var tickets = JsonSerializer.Serialize(new[] { new { id, from, to = "Mol", date = "2026-12-21" } });
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (!replay)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Mijn tickets");
        if (replay)
        {
            Assert.Contains("e-mailadres", reply);
            reply = await PostAsync(client, "user@example.com");
        }

        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        if (offset < 0)
        {
            Assert.StartsWith("Je tickets:", reply);
            Assert.Contains(id, reply);
        }
        else
        {
            Assert.DoesNotContain(id, reply);
            Assert.Equal(TicketTooLarge, reply);
        }
    }

    [Theory]
    [InlineData("2026-12-20T23:30:00Z")]
    [InlineData("2026-12-17T12:00:00Z")]
    public async Task Purchase_PlainMondayUsesBelgianCalendarAndKeepsThatDateUntilApproval(string now)
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse(now));
        using var model = new ScriptedModel(searchDate: "2026-12-28");
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, time: clock, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var offer = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op maandag.");
        Assert.Contains("Lommel → Oostende", ReadCardLines(offer));
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(offer));
        Assert.NotEmpty(searches);
        Assert.All(searches, search => Assert.Equal("2026-12-21", QueryHelpers.ParseQuery(search)["date"].ToString()));
        Assert.Empty(purchases);

        clock.Now = DateTimeOffset.Parse("2026-12-22T00:30:00+01:00");
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Koop dit dagticket.")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
    }

    [Theory]
    [InlineData("maandag in twee weken")]
    [InlineData("maandag over een week")]
    [InlineData("maandag over een paar weken")]
    [InlineData("maandag twee weken later")]
    [InlineData("maandag of de week erna")]
    [InlineData("maandag of dinsdag")]
    [InlineData("maandag van volgende week")]
    [InlineData("maandag van de volgende week")]
    [InlineData("volgende maandag")]
    [InlineData("Monday in 2 weeks")]
    public async Task Purchase_ModifiedMondayRequiresAFullDateInsteadOfOfferingThisMonday(string date)
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T10:00:00+01:00"));
        using var model = new ScriptedModel(searchDate: "2026-12-21");
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, time: clock, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, $"Koop een dagticket van Lommel naar Oostende op {date}.");

        Assert.Contains("volledige reisdatum", reply);
        Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(searches);
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_IndirectRequestKeepsItsWeekdayAcrossStationClarification()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T23:59:59+01:00"));
        using var model = new ScriptedModel(purchaseStationClarification: true);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches, time: clock);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal(StationClarification, await PostAsync(client, IndirectAmbiguousPurchase));
        clock.Now = clock.Now.AddSeconds(2);
        var offer = ReadCardLines(await PostAsync(client, ChosenStation));
        Assert.Contains("Lommel → Brussel-Noord", offer);
        Assert.Contains("Reisdatum: 21/12/2026", offer);
        Assert.Equal("2026-12-21", QueryHelpers.ParseQuery(Assert.Single(searches))["date"].ToString());
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData("Lommel", true)]
    [InlineData("Mol", false)]
    public async Task Purchase_StationClarificationPreservesOriginalOrigin(string origin, bool offerExpected)
    {
        using var model = new ScriptedModel(purchaseStationClarification: true, amendedOrigin: origin);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(StationClarification, await PostAsync(client, IndirectAmbiguousPurchase));
        var reply = await PostAsync(client, ChosenStation);

        if (offerExpected)
            Assert.Contains("Lommel → Brussel-Noord", ReadCardLines(reply));
        else
            Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData("Brussel-Noord", "23:00", false)]
    [InlineData("Brussel-Noord, liever na 08:00.", "08:00", true)]
    [InlineData("Brussel-Noord, zonder tijdsbeperking.", null, true)]
    public async Task Purchase_StationClarificationUsesTheRequestedTime(string stationReply, string? time, bool offerExpected)
    {
        using var model = new ScriptedModel(purchaseStationClarification: true);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches, emptyAfter23: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal(StationClarification, await PostAsync(client, IndirectAmbiguousPurchase.TrimEnd('.') + " na 23:00."));
        var reply = await PostAsync(client, stationReply);

        var availability = QueryHelpers.ParseQuery(Assert.Single(searches));
        if (time is null)
            Assert.False(availability.ContainsKey("departAfter"));
        else
            Assert.Equal(time, availability["departAfter"].ToString());
        if (offerExpected)
        {
            var offer = ReadCardLines(reply);
            Assert.Contains("Reisdatum: 21/12/2026", offer);
            Assert.Equal("Wil je dit dagticket kopen?", offer[^1]);
            if (time is not null)
                Assert.Contains($"vertrek vanaf {time}", offer);
        }
        else
            Assert.Equal(TicketPurchase.NoMatchingJourneys, reply);
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_DateCorrectionSurvivesAnUnrelatedTimetableRequest()
    {
        using var model = new ScriptedModel(purchaseStationClarification: true);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal(StationClarification, await PostAsync(client, IndirectAmbiguousPurchase.TrimEnd('.') + " na 08:00."));
        Assert.Equal(StationClarification, await PostAsync(client, PurchaseDateCorrection));
        await PostAsync(client, UnrelatedTimetable);
        var timetable = QueryHelpers.ParseQuery(Assert.Single(searches));
        Assert.Equal("2026-12-23", timetable["date"].ToString());
        Assert.False(timetable.ContainsKey("departAfter"));

        var offer = ReadCardLines(await PostAsync(client, ChosenStation));
        Assert.Contains("Lommel → Brussel-Noord", offer);
        Assert.Contains("Reisdatum: 22/12/2026", offer);
        Assert.Contains("vertrek vanaf 08:00", offer);
        var availability = QueryHelpers.ParseQuery(searches[^1]);
        Assert.Equal("2026-12-22", availability["date"].ToString());
        Assert.Equal("08:00", availability["departAfter"].ToString());
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData("maandag 21 december 2026", true)]
    [InlineData("Monday, 21 December 2026", true)]
    [InlineData("dinsdag 21 december 2026", false)]
    [InlineData("maandag of 21 december 2026", false)]
    [InlineData("volgende maandag 21 december 2026", false)]
    public async Task Purchase_FullDateAcceptsOnlyAnAgreeingWeekday(string date, bool offerExpected)
    {
        using var model = new ScriptedModel(searchDate: "2026-12-21");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, $"Koop een dagticket van Lommel naar Oostende op {date}.");
        if (offerExpected)
        {
            var offer = ReadCardLines(reply);
            Assert.Contains("Lommel → Oostende", offer);
            Assert.Contains("Reisdatum: 21/12/2026", offer);
        }
        else
        {
            Assert.Contains("volledige reisdatum", reply);
            Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        }
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_TwoStatedDatesRequireClarification()
    {
        using var model = new ScriptedModel(searchDate: "2026-12-22");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 of 22 december 2026.");
        Assert.Contains("volledige reisdatum", reply);
        Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_ChangedDateRechecksAvailabilityAndCancellationClearsTheNewOffer()
    {
        const string change = "Toch liever dinsdag.";
        using var model = new ScriptedModel(purchaseDateChange: change, listTickets: true);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("21/12/2026", await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op maandag."));
        Assert.Contains("22/12/2026", await PostAsync(client, change));
        Assert.Contains(searches, search => QueryHelpers.ParseQuery(search)["date"] == "2026-12-22");
        Assert.Contains("22/12/2026", await PostAsync(client, "Ik bevestig voor 21 december 2026."));
        Assert.Empty(purchases);

        await PostAsync(client, "Nee bedankt, laat maar.");
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(purchases);
        Assert.Contains("019b3f2a-1111-7000-8000-000000000099", await PostAsync(client, "Mijn tickets"));
    }

    [Fact]
    public async Task Purchase_UnspecifiedDateChangeWaitsForTheReplacementDateAndFreshApproval()
    {
        using var model = new ScriptedModel(purchaseDateChange: UnspecifiedPurchaseDateChange, searchDate: "2026-12-22");
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var original = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op maandag na 08:00.");
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(original));
        searches.Clear();

        var clarification = await PostAsync(client, UnspecifiedPurchaseDateChange);
        Assert.Contains("volledige reisdatum", clarification);
        Assert.DoesNotContain("Wil je dit dagticket kopen?", clarification);
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(searches);
        Assert.Empty(purchases);

        var replacement = ReadCardLines(await PostAsync(client, PurchaseDateCorrection));
        Assert.Contains("Reisdatum: 22/12/2026", replacement);
        Assert.Contains("Lommel → Oostende", replacement);
        Assert.Contains("vertrek vanaf 08:00", replacement);
        Assert.Equal("Wil je dit dagticket kopen?", replacement[^1]);
        Assert.NotEmpty(searches);
        Assert.All(searches, search =>
        {
            var availability = QueryHelpers.ParseQuery(search);
            Assert.Equal("Lommel", availability["from"].ToString(), ignoreCase: true);
            Assert.Equal("Oostende", availability["to"].ToString(), ignoreCase: true);
            Assert.Equal("2026-12-22", availability["date"].ToString());
            Assert.Equal("08:00", availability["departAfter"].ToString());
        });
        Assert.Empty(purchases);

        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("2026-12-22", purchase.RootElement.GetProperty("date").GetString());
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
    }

    [Fact]
    public async Task Purchase_AmbiguousStationDoesNotOfferTheModelsChoice()
    {
        using var model = new ScriptedModel(searchTo: "Brussel-Centraal");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Brussel op maandag.");
        Assert.Contains("Brussel-Centraal", reply);
        Assert.Contains("Brussel-Noord", reply);
        Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData("Mol")]
    [InlineData("Geel")]
    public async Task Purchase_ChangedStationKeepsTheDateAndChecksTheRequestedDestination(string searchDestination)
    {
        const string change = "Naar Mol in plaats daarvan.";
        const string account = "019b3f2a-1111-7000-8000-000000000002";
        const string receipt = """{"id":"ticket-1","from":"Lommel","to":"Mol","date":"2026-12-22"}""";
        using var model = new ScriptedModel(purchaseDestinationChange: change, amendedDestination: searchDestination);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches,
            purchaseAccount: account, purchaseResponse: (HttpStatusCode.Created, receipt));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login other@example.com");

        var original = ReadCardLines(await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op dinsdag."));
        Assert.Contains("Lommel → Oostende", original);
        Assert.Contains("Reisdatum: 22/12/2026", original);
        var offer = await PostAsync(client, change);
        if (searchDestination != "Mol")
        {
            Assert.DoesNotContain("Wil je dit dagticket kopen?", offer);
            Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
            Assert.Empty(purchases);
            return;
        }

        Assert.Contains("Lommel → Mol", ReadCardLines(offer));
        Assert.Contains("Reisdatum: 22/12/2026", ReadCardLines(offer));
        Assert.Contains(searches, search =>
            QueryHelpers.ParseQuery(search)["to"] == "Mol" && QueryHelpers.ParseQuery(search)["date"] == "2026-12-22");
        Assert.Empty(purchases);

        Assert.Contains("gekocht: Lommel → Mol op 22/12/2026", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Lommel", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Mol", purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-22", purchase.RootElement.GetProperty("date").GetString());
        Assert.False(purchase.RootElement.TryGetProperty("journeyId", out _));
    }

    [Theory]
    [InlineData(false, "Mol")]
    [InlineData(true, "Mol")]
    [InlineData(false, "Geel")]
    [InlineData(true, "Geel")]
    public async Task Purchase_UnspecifiedStationChangeWaitsForTheReplacementAndFreshApproval(bool origin, string searchedStation)
    {
        var change = origin ? "Een ander vertrekstation graag." : "Een ander aankomststation graag.";
        var from = origin ? "Mol" : "Lommel";
        var to = origin ? "Oostende" : "Mol";
        var receipt = $$"""{"id":"ticket-1","from":"{{from}}","to":"{{to}}","date":"2026-12-22"}""";
        using var model = new ScriptedModel(purchaseDestinationChange: origin ? null : change,
            amendedDestination: origin ? null : searchedStation, purchaseOriginChange: origin ? change : null,
            amendedOrigin: origin ? searchedStation : null);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches,
            purchaseResponse: (HttpStatusCode.Created, receipt));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var original = ReadCardLines(await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op dinsdag na 08:00."));
        Assert.Contains("Lommel → Oostende", original);
        searches.Clear();

        var clarification = await PostAsync(client, change);
        Assert.Empty(searches);
        Assert.Contains(origin ? "vertrekstation" : "aankomststation", clarification);
        Assert.DoesNotContain("Wil je dit dagticket kopen?", clarification);
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));

        var replacement = await PostAsync(client, "Mol.");
        Assert.Empty(purchases);
        Assert.NotEmpty(searches);
        if (searchedStation != "Mol")
        {
            Assert.DoesNotContain("Wil je dit dagticket kopen?", replacement);
            Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
            Assert.Empty(purchases);
            return;
        }

        var offer = ReadCardLines(replacement);
        Assert.Contains($"{from} → {to}", offer);
        Assert.Contains("Reisdatum: 22/12/2026", offer);
        Assert.Contains("vertrek vanaf 08:00", offer);
        Assert.Equal("Wil je dit dagticket kopen?", offer[^1]);
        Assert.All(searches, search =>
        {
            var availability = QueryHelpers.ParseQuery(search);
            Assert.Equal(from, availability["from"].ToString(), ignoreCase: true);
            Assert.Equal(to, availability["to"].ToString(), ignoreCase: true);
            Assert.Equal("2026-12-22", availability["date"].ToString());
            Assert.Equal("08:00", availability["departAfter"].ToString());
        });
        Assert.Contains($"gekocht: {from} → {to}", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Purchase_ChoosingADepartureLeavesTheOfferPendingButRequiresFreshApproval()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var offer = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op maandag.");
        Assert.Contains("Dagticket", ReadCardLines(offer));
        Assert.Contains("Trein 2", ReadCardLines(await PostAsync(client, PickSecond)));
        Assert.Equal(offer, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Purchase_CanBeCancelledInOrdinaryLanguageWhileAwaitingEmail()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Contains("Wil je dit dagticket kopen?",
            await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026."));
        Assert.Equal(AgentChatService.LoginPrompt, await PostAsync(client, "Bevestig aankoop"));

        Assert.Equal("De actie is geannuleerd.", await PostAsync(client, "Cancel the purchase. Do not buy the ticket."));
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_AccountRejectionRequiresFreshApprovalInsteadOfReplayingOnLogin()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, purchaseFailures: [HttpStatusCode.Unauthorized]);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("Dagticket", ReadCardLines(await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op maandag.")));
        Assert.Equal(AgentChatService.LoginPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Single(purchases);
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "user@example.com"));
        Assert.Single(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Equal(2, purchases.Count);
    }

    [Fact]
    public async Task PurchaseAndTickets_PreservesConfirmationAndPurchasesOnlyAfterConsent()
    {
        using var model = new ScriptedModel(listTickets: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, PurchaseAndTickets);
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Purchase_WithNoDepartures_DoesNotDisplayModelReceipt()
    {
        using var model = new ScriptedModel(strayBuy: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, """{"total":0,"journeys":[]}""", purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026.");

        Assert.Equal(TicketPurchase.NoMatchingJourneys, reply);
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData(CardRequest)]
    [InlineData("Toon in een adaptive card, niet in gewone tekst.")]
    [InlineData("Waar stopt de trein?")]
    [InlineData("Toon waar de trein stopt.")]
    public async Task SingleJourney_ExplicitRequestShowsVerticalRouteWithoutShowJourney(string message)
    {
        using var model = new ScriptedModel(selectJourney: false);
        using var fixture = JsonDocument.Parse(Journeys);
        var single = $$"""{"total":1,"journeys":[{{fixture.RootElement.GetProperty("journeys")[0].GetRawText()}}]}""";
        await using var app = await StartAsync(model, single);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Lommel → Oostende", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
        using var priorSearch = JsonDocument.Parse(model.SearchResult!);
        var reply = await PostAsync(client, message);
        using var freshSearch = JsonDocument.Parse(model.SearchResult!);
        Assert.NotEqual(priorSearch.RootElement.GetProperty("searchId").GetString(),
            freshSearch.RootElement.GetProperty("searchId").GetString());
        Assert.Equal(new[]
        {
            "Lommel → Oostende", "● Lommel", "Trein 1", "○ Brecht", "● Oostende", DepartureAnswer
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData(true, "2026-12-21", "21/12")]
    [InlineData(false, "2026-12-22", "22/12")]
    public async Task NextJourneyCard_ShowsTheFirstDayWithADeparture(
        bool hasDepartureToday, string date, string cardDate)
    {
        using var model = new ScriptedModel(selectJourney: false, firstDateOmitted: true);
        using var fixture = JsonDocument.Parse(Journeys);
        var journey = fixture.RootElement.GetProperty("journeys")[0].GetRawText()
            .Replace("2026-12-21", date).Replace("T08:00:00", "T11:00:00");
        var departure = $$"""{"total":1,"journeys":[{{journey}}]}""";
        const string empty = """{"total":0,"journeys":[]}""";
        await using var app = await StartAsync(model,
            hasDepartureToday ? departure : empty, refreshedJourneys: hasDepartureToday ? empty : departure);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, "Toon de volgende trein in een adaptive card.");

        using var card = JsonDocument.Parse(reply);
        Assert.Equal($"{cardDate} 11:00", card.RootElement.GetProperty("body")[1]
            .GetProperty("columns")[0].GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(CardRequest, null)]
    [InlineData("Waar stopt de trein?", null)]
    [InlineData("Lijst van reizen", true)]
    public async Task MultipleJourneys_ShowNumberedDeparturesWithoutPickingARoute(string message, bool? asCard)
    {
        using var model = new ScriptedModel(selectJourney: false, asCard: asCard);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var lines = ReadCardLines(await PostAsync(client, message));
        Assert.Equal(new[]
        {
            "Vertrektijden",
            lines[1],
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            "Kies een reisnummer om het traject te zien.",
            DepartureAnswer
        }, lines);
        Assert.StartsWith("Kaart ", lines[1]);
    }

    [Theory]
    [InlineData("{\"total\":0,\"journeys\":[]}")]
    [InlineData("{\"journeys\":[null]}")]
    [InlineData("{\"journeys\":[{}]}")]
    [InlineData("{\"journeys\":[],\"journeys\":[{}]}")]
    [InlineData("{broken")]
    public async Task EmptyOrMalformedJourneys_KeepThePlainTextReply(string journeys)
    {
        using var model = new ScriptedModel(selectJourney: false, asCard: true);
        await using var app = await StartAsync(model, journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, CardRequest));
    }

    [Fact]
    public async Task MixedValidAndMalformedJourneys_DoNotProduceAPartialCard()
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys.Replace("\"isBus\":true", "\"isBus\":null"));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, CardRequest));
    }

    [Fact]
    public async Task AmbiguousSearchResults_KeepTheModelText()
    {
        using var model = new ScriptedModel(selectJourney: false, searchTwice: true);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, CardRequest));
    }

    [Fact]
    public async Task OrdinaryJourneySearch_ReturnsDeparturesCardWithoutAskingForOne()
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData(DepartureAnswer)]
    public async Task SelectedJourney_ModelTextOnlyRequestShowsRouteAsText(string modelReply)
    {
        using var model = new ScriptedModel(asCard: false, cardOnlyReply: modelReply);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var expected = string.Join("\n", new[]
        {
            "Lommel → Oostende",
            "Trein 2 · 21/12 09:00 → 21/12 10:00",
            "Lommel",
            "Mol",
            "Antwerpen-Centraal",
            "Overstap: Antwerpen-Centraal",
            "Vervangbus · 21/12 10:10 → 21/12 13:00",
            "Antwerpen-Centraal",
            "Brugge",
            "Oostende"
        });
        if (modelReply.Length > 0)
            expected += "\n" + modelReply;
        Assert.Equal(expected, await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectedJourney_ShowsApprovedCreditAndOnlyEligibleEndpointImages(
        bool departureApproved)
    {
        const string approved = """
            {"imageUrl":"https://images.example.com/station.jpg","credit":{
              "title":"Station photo","author":"Photographer","preferredAttribution":"Photographer on Commons",
              "license":"CC BY 4.0","licenseUrl":"https://creativecommons.org/licenses/by/4.0/",
              "sourceUrl":"https://commons.wikimedia.org/wiki/File:Station_(photo).jpg","changes":"cropped"}}
            """;
        const string placeholder = """{"imageUrl":"https://images.example.com/placeholder.png","credit":null}""";
        var response = JsonNode.Parse(Journeys)!;
        var selected = response["journeys"]![1]!;
        selected["departurePhoto"] = JsonNode.Parse(departureApproved ? approved : placeholder);
        selected["arrivalPhoto"] = departureApproved ? JsonNode.Parse(placeholder) : null;
        if (!departureApproved)
        {
            var last = selected["legs"]![1]!;
            last["to"] = "Aken West";
            last["stationNames"]![2] = "Aken West";
        }

        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, response.ToJsonString());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var card = JsonDocument.Parse(await PostAsync(client, "Toon de tweede reis."));
        var body = card.RootElement.GetProperty("body").EnumerateArray().ToArray();
        var images = body.Where(block => block.GetProperty("type").GetString() == "Image").ToArray();
        var texts = CardLines(body).ToArray();
        Assert.Contains("● Overstap: Antwerpen-Centraal", texts);
        Assert.Equal(departureApproved ? 2 : 1, images.Length);
        if (departureApproved)
        {
            Assert.Equal("https://images.example.com/station.jpg", images[0].GetProperty("url").GetString());
            Assert.Contains("Lommel", images[0].GetProperty("altText").GetString());
            Assert.Contains("Oostende", images[1].GetProperty("altText").GetString());
            var credit = Assert.Single(texts, text => text.Contains("Photographer on Commons"));
            Assert.Contains("Station photo", credit);
            Assert.Contains("https://commons.wikimedia.org/wiki/File:Station_%28photo%29.jpg", credit);
            Assert.Contains("[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)", credit);
            Assert.Contains("cropped", credit);
        }
        else
        {
            Assert.Contains("Lommel", images[0].GetProperty("altText").GetString());
            Assert.DoesNotContain(texts, text => text.Contains("Photographer"));
        }
        Assert.Equal("https://images.example.com/placeholder.png", images[^1].GetProperty("url").GetString());
        Assert.DoesNotContain("images.example.com", model.SearchResult);
    }

    [Fact]
    public async Task Departures_DoNotRenderEndpointPhotos()
    {
        var response = JsonNode.Parse(Journeys)!;
        response["journeys"]![0]!["arrivalPhoto"] = JsonNode.Parse(
            """{"imageUrl":"https://images.example.com/placeholder.png","credit":null}""");
        using var model = new ScriptedModel(selectJourney: false, asCard: true);
        await using var app = await StartAsync(model, response.ToJsonString());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, CardRequest);

        Assert.Equal("Vertrektijden", ReadCardLines(reply)[0]);
        Assert.DoesNotContain("images.example.com", reply);
    }

    [Fact]
    public async Task SelectedJourney_PutsIntermediateArrivalTimeBesideItsStation()
    {
        var response = JsonNode.Parse(Journeys)!;
        response["journeys"]![1]!["legs"]![0]!["intermediateArrivalTimes"] =
            JsonNode.Parse("""["2026-12-21T09:18:00"]""");
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, response.ToJsonString());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var card = JsonDocument.Parse(await PostAsync(client, "Toon de tweede reis."));

        var rows = card.RootElement.GetProperty("body").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "ColumnSet").ToArray();
        Assert.Contains(rows, row => row.GetProperty("columns")[0].GetProperty("items")[0]
            .GetProperty("text").GetString() == "09:18" && row.GetProperty("columns")[1].GetProperty("items")[0]
            .GetProperty("text").GetString() == "○ Mol");
        Assert.DoesNotContain("intermediateArrivalTimes", model.SearchResult);
    }

    [Fact]
    public async Task OneSuccessfulSearchAndOneEmptySearch_ShowTheSuccessfulDeparturesCard()
    {
        using var model = new ScriptedModel(selectJourney: false, searchTwice: true);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: """{"total":0,"journeys":[]}""");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var lines = ReadCardLines(await PostAsync(client, CardRequest));
        Assert.StartsWith("Kaart ", lines[1]);
        Assert.Equal(new[]
        {
            "Vertrektijden", lines[1],
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            "Kies een reisnummer om het traject te zien.",
            DepartureAnswer
        }, lines);
    }

    [Theory]
    [InlineData("[]", "Je hebt geen tickets.")]
    [InlineData("invalid", "Je tickets konden niet worden opgehaald.")]
    public async Task LargePlainTextDepartures_WithTicketOutcome_OnlyAllowDisplayedSelections(string tickets, string expected)
    {
        const int total = 500;
        var start = new DateTime(2026, 12, 21, 8, 0, 0);
        var journeys = JsonSerializer.Serialize(new
        {
            total,
            journeys = Enumerable.Range(0, total).Select(index => new
            {
                legs = new[]
                {
                    new
                    {
                        from = "Lommel " + new string('x', 100), to = "Oostende",
                        trainNumber = (index + 1).ToString(),
                        departure = start.AddMinutes(index), arrival = start.AddMinutes(index + 60),
                        stationNames = new[] { "Lommel " + new string('x', 100), "Oostende" }, isBus = false,
                        gtfsTripId = $"T{index + 1}", serviceDate = "2026-12-21",
                        boardingStopSequence = 1, alightingStopSequence = 2
                    }
                }
            })
        });
        using var model = new ScriptedModel(listTickets: true, refreshSelection: true, firstLimit: total, refreshLimit: total);
        await using var app = await StartAsync(model, journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, DeparturesAndTickets);

        Assert.StartsWith("Vertrektijden", reply);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        Assert.Contains(expected, reply);
        var lines = reply.Split('\n');
        model.DeparturesCardReference = lines.Single(line => line.StartsWith("Kaart ", StringComparison.Ordinal))["Kaart ".Length..];
        var shown = lines.Skip(2).TakeWhile((line, index) => line.StartsWith($"{index + 1}. ")).Count();
        Assert.InRange(shown, 1, total - 1);
        Assert.Contains($"Niet getoond: {total - shown}.", reply);
        Assert.Contains("Trein 1", ReadCardLines(await PostAsync(client, "Toon reis 1")));
        Assert.Equal("Kies een geldig reisnummer van de eerdere kaart.", await PostAsync(client, $"Toon reis {shown + 1}"));
    }

    [Fact]
    public async Task LargeDepartureCard_FitsTheSizeBudgetAndOnlyDisplayedNumbersCanBeSelected()
    {
        const int total = 500;
        var departures = new JsonArray();
        var start = new DateTime(2026, 12, 21, 8, 0, 0);
        for (var index = 0; index < total; index++)
        {
            var from = index < 12 ? "Lommel " + new string('é', 650) : "Lommel";
            departures.Add(JsonSerializer.SerializeToNode(new
            {
                legs = new[]
                {
                    new
                    {
                        from, to = "Oostende", trainNumber = (index + 1).ToString(),
                        departure = start.AddMinutes(index), arrival = start.AddMinutes(index + 60),
                        stationNames = new[] { from, "Oostende" }, isBus = false,
                        gtfsTripId = $"T{index + 1}", serviceDate = "2026-12-21",
                        boardingStopSequence = 1, alightingStopSequence = 2
                    }
                }
            }));
        }

        var original = new JsonObject { ["total"] = total, ["journeys"] = departures }.ToJsonString();
        var first = departures[0];
        departures.RemoveAt(0);
        departures.Insert(1, first);
        var refreshed = $$"""{"total":{{total}},"journeys":{{departures.ToJsonString()}}}""";
        using var model = new ScriptedModel(refreshSelection: true, firstLimit: total, refreshLimit: 20);
        await using var app = await StartAsync(model, original, refreshedJourneys: refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, CardRequest);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        var lines = ReadCardLines(reply);
        var shown = lines.Skip(2).TakeWhile((line, index) => line.StartsWith($"{index + 1}. ")).ToArray();
        Assert.InRange(shown.Length, 2, 19);
        Assert.Contains($"Niet getoond: {total - shown.Length}. Verfijn je zoekopdracht om andere vertrektijden te zien.", lines);

        for (var number = 1; number <= shown.Length; number++)
        {
            Assert.Contains($"21/12 {start.AddMinutes(number - 1):HH:mm}", shown[number - 1]);
            Assert.Contains($"Trein {number}", ReadCardLines(await PostAsync(client, $"Toon reis {number}")));
        }

        Assert.Equal("Kies een geldig reisnummer van de eerdere kaart.",
            await PostAsync(client, $"Toon reis {shown.Length + 1}"));
    }

    private static string[] ReadCardLines(string reply)
    {
        using var card = JsonDocument.Parse(reply);
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        return CardLines(card.RootElement.GetProperty("body").EnumerateArray()).ToArray();
    }

    private static IEnumerable<string> CardLines(IEnumerable<JsonElement> items) => items.SelectMany(item =>
        item.GetProperty("type").GetString() switch
        {
            "ColumnSet" => CardLines(item.GetProperty("columns")[1].GetProperty("items").EnumerateArray()),
            "Container" => CardLines(item.GetProperty("items").EnumerateArray()),
            "TextBlock" => [item.GetProperty("text").GetString()!],
            _ => []
        });

    [Theory]
    [InlineData("")]
    [InlineData(ModelCard)]
    public async Task SelectedJourney_ReturnsAnAdaptiveCardStringWithStationsTransfersAndReplacementBus(string modelReply)
    {
        using var model = new ScriptedModel(cardOnlyReply: modelReply);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende.");

        using var search = JsonDocument.Parse(model.SearchResult!);
        Assert.False(string.IsNullOrWhiteSpace(search.RootElement.GetProperty("searchId").GetString()));
        Assert.Equal(2, search.RootElement.GetProperty("total").GetInt32());
        var journeys = search.RootElement.GetProperty("journeys").EnumerateArray().ToArray();
        Assert.Equal(new[] { "1", "2" }, journeys.Select(journey =>
            journey.GetProperty("legs")[0].GetProperty("trainNumber").GetString()));
        Assert.All(journeys.SelectMany(journey => journey.GetProperty("legs").EnumerateArray()),
            leg => Assert.False(leg.TryGetProperty("stationNames", out _)));

        using var card = JsonDocument.Parse(reply);
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        Assert.Equal("1.0", card.RootElement.GetProperty("version").GetString());
        var lines = CardLines(card.RootElement.GetProperty("body").EnumerateArray()).ToArray();
        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "● Lommel",
            "Trein 2",
            "○ Mol",
            "○ Antwerpen-Centraal",
            "● Overstap: Antwerpen-Centraal",
            "Vervangbus",
            "○ Brugge",
            "● Oostende"
        }, lines);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
    }

    [Fact]
    public async Task SelectedJourney_PreservesTheDepartureAnswerInTheSameCard()
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var card = JsonDocument.Parse(await PostAsync(client, CombinedRequest));
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        var lines = CardLines(card.RootElement.GetProperty("body").EnumerateArray()).ToArray();
        Assert.Contains("○ Mol", lines);
        Assert.Single(lines, line => line == DepartureAnswer);
    }

    [Theory]
    [InlineData(null, null, null, false, false)]
    [InlineData(5, null, null, false, false)]
    [InlineData(null, "08:00", "08:00:00", false, false)]
    [InlineData(null, "08:00", "08:00", true, false)]
    [InlineData(null, null, null, false, true)]
    public async Task RefreshingShownDepartures_KeepsNumbersTiedToTheShownCard(
        int? refreshLimit, string? firstDepartAfter, string? refreshDepartAfter, bool firstDateOmitted,
        bool lowercaseRefresh)
    {
        using var model = new ScriptedModel(refreshSelection: true, refreshLimit: refreshLimit,
            firstDepartAfter: firstDepartAfter, refreshDepartAfter: refreshDepartAfter,
            firstDateOmitted: firstDateOmitted, lowercaseRefresh: lowercaseRefresh);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(shown));

        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "● Lommel", "Trein 2",
            "○ Mol",
            "○ Antwerpen-Centraal",
            "● Overstap: Antwerpen-Centraal",
            "Vervangbus",
            "○ Brugge",
            "● Oostende"
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData("1", "Trein 1")]
    [InlineData("2", "Trein 2")]
    public async Task ReplyingWithADepartureNumber_ImmediatelyShowsThatJourney(string number, string train)
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));
        Assert.Equal("Kies een reisnummer dat op de kaart staat.", await PostAsync(client, "3"));

        var reply = await PostAsync(client, number);

        Assert.Contains(train, ReadCardLines(reply));
    }

    [Theory]
    [InlineData("Toon eens 2")]
    [InlineData("Toon enss de route van 2")]
    [InlineData("Kan je de route van optie 2 tonen?")]
    public async Task ShowingOptionTwoFromDeparturesKeepsTheOriginalJourneyAndCanRepeatItsRoute(string selection)
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen")));
        var route = ReadCardLines(await PostAsync(client, selection));
        Assert.Contains("Trein 2", route);
        Assert.Contains("● Overstap: Antwerpen-Centraal", route);
        Assert.Equal(route, ReadCardLines(await PostAsync(client, "Kan je me de route tonen?")));
    }

    [Fact]
    public async Task ShowingOptionTwoFromPlainTextDeparturesKeepsTheOriginalJourney()
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var departures = await PostAsync(client, "Toon de vertrektijden in gewone tekst.");
        Assert.Contains("2. Lommel → Oostende · 21/12 09:00", departures);
        var route = await PostAsync(client, "Toon eens 2");
        Assert.StartsWith("Lommel → Oostende", route);
        Assert.Contains("Trein 2", route);
        Assert.Contains("Overstap: Antwerpen-Centraal", route);
    }

    [Fact]
    public async Task BareYesCannotStartATicketOfferEvenIfTheModelCallsThePurchaseTool()
    {
        using var model = new ScriptedModel(strayBuy: true, proposeIfNeeded: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "ja");

        Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
        Assert.DoesNotContain("Welk dagticket wil je kopen?", reply);
        Assert.DoesNotContain("ticket-1", reply);
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task ReplyingWithAStationNumber_UsesTheDisplayedOrderAndClosesTheList()
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));
        var choices = await PostAsync(client, StationDetailsQuestion);
        Assert.Contains("4. Antwerpen-Luchtbal", choices);
        Assert.Contains("Kies een stationsnummer", await PostAsync(client, "99"));

        var reply = await PostAsync(client, "4");
        var lines = ReadCardLines(reply);
        Assert.Equal("Antwerpen-Luchtbal", lines[0]);
        Assert.Contains("Er vertrekt 1 trein in de komende 24 uur.", lines);
        Assert.Contains("- Morgen 00:20 · Trein 1234 · Essen", lines);
        Assert.Contains("Geschatte buurstations", lines);
        Assert.Contains("- Antwerpen-Centraal\n- Noorderkempen", lines);
        using var card = JsonDocument.Parse(reply);
        var body = card.RootElement.GetProperty("body");
        foreach (var title in new[] { "Vertrektijden", "Geschatte buurstations" })
        {
            var heading = Assert.Single(body.EnumerateArray(),
                item => item.TryGetProperty("text", out var text) && text.ValueEquals(title));
            Assert.Equal("Medium", heading.GetProperty("size").GetString());
            Assert.Equal("Bolder", heading.GetProperty("weight").GetString());
        }
        var image = Assert.Single(body.EnumerateArray(),
            item => item.GetProperty("type").ValueEquals("Image"));
        Assert.Equal("https://example.com/station.png", image.GetProperty("url").GetString());
        Assert.Equal("stretch", image.GetProperty("size").GetString());
        Assert.Contains("Kies", await PostAsync(client, "4"));
    }

    [Fact]
    public async Task ExactStationRequest_OpensTheStationWithoutASelection()
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Antwerpen-Luchtbal", ReadCardLines(await PostAsync(client, ExactStationDetailsQuestion))[0]);
    }

    [Fact]
    public async Task ExactStationAndTicketList_ShowTicketTextInsideStationCard()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var lines = ReadCardLines(await PostAsync(client, ExactStationDetailsQuestion + " Mijn tickets"));

        Assert.Equal("Antwerpen-Luchtbal", lines[0]);
        Assert.Contains(lines, line => line.Contains("019b3f2a-1111-7000-8000-000000000099"));
        Assert.DoesNotContain(lines, line => line.Contains("\"type\":\"AdaptiveCard\""));
    }

    [Fact]
    public async Task ExactStationAndTickets_WhenLoggedOut_ShowsPlainTextAndReplaysAfterLogin()
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, ExactStationDetailsQuestion + " Mijn tickets");

        Assert.False(reply.TrimStart().StartsWith("{"));
        Assert.Contains("Antwerpen-Luchtbal", reply);
        Assert.Contains("1234", reply);
        Assert.Contains("e-mailadres", reply);
        Assert.Contains("019b3f2a-1111-7000-8000-000000000099", await PostAsync(client, "user@example.com"));
    }

    [Theory]
    [InlineData("invalid", "Je tickets konden niet worden opgehaald.")]
    [InlineData("[]", "Je hebt geen tickets.")]
    public async Task ExactStationAndTickets_WithTicketOutcome_ShowsPlainText(string tickets, string expected)
    {
        using var model = new ScriptedModel(listTickets: true);
        await using var app = await StartAsync(model, Journeys, new List<string>(), tickets: tickets);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, ExactStationDetailsQuestion + " Mijn tickets");

        Assert.False(reply.TrimStart().StartsWith("{"));
        Assert.Contains("Antwerpen-Luchtbal", reply);
        Assert.Contains("1234", reply);
        Assert.Contains(expected, reply);
    }

    [Theory]
    [InlineData("full", "[]", "Geen vertrekken om te tonen in de komende 24 uur.")]
    [InlineData("partial", """[{"departure":"2026-12-22T00:20:00","trainNumber":"1234","destination":"Essen"}]""",
        "De dienstregeling is maar voor een deel van de komende 24 uur beschikbaar.")]
    [InlineData("unavailable", "[]", "De dienstregeling is niet beschikbaar voor de komende 24 uur.")]
    public async Task StationCard_ExplainsDepartureCoverage(string coverage, string departures, string expected)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys, stationDetails: $$"""
            {"name":"Antwerpen-Luchtbal","photo":{"imageUrl":"https://example.com/station.png"},
             "departures":{{departures}},"hasMoreDepartures":false,"estimatedNeighbours":[],"departureCoverage":"{{coverage}}"}
            """);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var lines = ReadCardLines(await PostAsync(client, ExactStationDetailsQuestion));

        Assert.Contains(lines, line => line.StartsWith(expected, StringComparison.Ordinal));
        if (coverage == "partial")
            Assert.Contains("- Morgen 00:20 · Trein 1234 · Essen", lines);
    }

    [Fact]
    public async Task NumberedJourneyClarification_ContinuesTheJourneyWithTheSelectedStation()
    {
        using var model = new ScriptedModel(numberedStationClarification: true);
        var requests = new List<string>();
        await using var app = await StartAsync(model, Journeys, requests: requests);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("2. Brussel-Noord", await PostAsync(client, StationQuestion));
        Assert.Contains("Kies een stationsnummer", await PostAsync(client, "0"));
        Assert.Empty(requests);

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, "2")));
        Assert.Contains("from=Brussel-Noord&to=Mol", Assert.Single(requests));
    }

    [Theory]
    [InlineData("Brussel-Noord", "2026-12-21", true, "")]
    [InlineData("Brussel-Noord", "2026-12-21", true, " op 21 december 2026")]
    [InlineData("Brussel-Noord", "2026-12-28", true, " op maandag")]
    [InlineData("Brussel-Centraal", "2026-12-21", false, " op 21 december 2026")]
    [InlineData("Brussel-Noord", "2026-12-22", false, " op 21 december 2026")]
    public async Task NumberedPurchaseClarification_RequiresConfirmationOfTheSelectedStationAndOriginalDate(
        string searchFrom, string searchDate, bool canConfirm, string dateWording)
    {
        using var model = new ScriptedModel(numberedStationClarification: true, searchDate: searchDate,
            clarifiedFrom: searchFrom);
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T23:59:59+01:00"));
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, time: clock);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("2. Brussel-Noord", await PostAsync(client, "Koop een dagticket van Brussel naar Mol" + dateWording));
        clock.Now = clock.Now.AddSeconds(2);
        var reply = await PostAsync(client, "2");
        Assert.Empty(purchases);

        if (!canConfirm)
        {
            Assert.DoesNotContain("Wil je dit dagticket kopen?", reply);
            Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Ik bevestig"));
            Assert.Empty(purchases);
            return;
        }

        var proposal = ReadCardLines(reply);
        Assert.Contains("Brussel-Noord → Mol", proposal);
        Assert.Contains("Reisdatum: 21/12/2026", proposal);
        Assert.Contains("Wil je dit dagticket kopen?", proposal);
        await PostAsync(client, "Ik bevestig");
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Brussel-Noord", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Mol", purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
    }

    [Fact]
    public async Task FreshSearchAfterShowingDepartures_UsesTheNewOrder()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            ReadCardLines(await PostAsync(client, CardRequest)));

        var reply = await PostAsync(client, FreshDepartureRequest);

        Assert.Contains("Trein 2", ReadCardLines(reply));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectingAnEarlierDeparture_WhenTheRefreshIsTruncated(bool retryStillTruncated)
    {
        using var model = new ScriptedModel(refreshSelection: true, refreshLimit: 1,
            firstDepartAfter: "08:00", refreshDepartAfter: "08:00");
        var refreshed = retryStillTruncated
            ? UpdatedJourneysWithoutSecond.Replace("\"total\":2", "\"total\":501")
            : Journeys;
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reference = CardReference(await PostAsync(client, CardRequest));
        model.DeparturesCardReference = reference;
        var reply = await PostAsync(client, "Toon de tweede reis van kaart 1.");

        if (retryStillTruncated)
        {
            Assert.Contains(SelectionUnverified, reply);
            Assert.Contains(SelectionUnverified, await PostAsync(client, "Toon de tweede reis van kaart 1."));
            using var search = JsonDocument.Parse(model.SearchResult!);
            Assert.Equal(reference, Assert.Single(search.RootElement.GetProperty("matchingDeparturesCardReferences")
                .EnumerateArray()).GetString());
        }
        else
        {
            Assert.Contains("Trein 2", ReadCardLines(reply));
        }
    }

    [Fact]
    public async Task SelectingAnEarlierDeparture_WhenTheRefreshIsEmpty_ConfirmsThatNoDeparturesRemain()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: """{"total":0,"journeys":[]}""");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reference = CardReference(await PostAsync(client, CardRequest));
        model.DeparturesCardReference = reference;

        Assert.Equal(NoDepartures, await PostAsync(client, "Toon de tweede reis van kaart 1."));
        using var search = JsonDocument.Parse(model.SearchResult!);
        Assert.Equal(reference, Assert.Single(search.RootElement.GetProperty("matchingDeparturesCardReferences")
            .EnumerateArray()).GetString());
    }

    [Fact]
    public async Task SelectingFromAnEarlierCardWithDifferentSearchFilters_AsksForClarification()
    {
        using var model = new ScriptedModel(refreshSelection: true, firstDepartAfter: "08:00",
            refreshDepartAfter: "09:00");
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));

        Assert.Equal(Clarification, await PostAsync(client, "Toon reis 2 van de vorige kaart."));
    }

    [Theory]
    [InlineData(1, "Trein 1")]
    [InlineData(2, "Trein 2")]
    [InlineData(3, null)]
    [InlineData(null, null)]
    public async Task SelectingAfterTwoCardsWithTheSameFilters_UsesTheReferencedCard(int? reference, string? expectedLeg)
    {
        using var model = new ScriptedModel(refreshSelection: true, departureCardsBeforeSelection: 2);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var first = ReadCardLines(await PostAsync(client, CardRequest));
        var second = ReadCardLines(await PostAsync(client, CardRequest));
        var firstReference = first[1]["Kaart ".Length..];
        var secondReference = second[1]["Kaart ".Length..];
        model.DeparturesCardReference = reference switch { 1 => firstReference, 2 => secondReference, 3 => Guid.NewGuid().ToString("N"), _ => null };
        Assert.Contains("1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0", first);
        Assert.Contains("1. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1", second);

        var request = reference is { } number ? $"Toon de eerste reis van kaart {number}." : "Toon de eerste reis.";
        var reply = await PostAsync(client, request);

        if (expectedLeg is null)
            Assert.Equal(reference == 3 ? CardExpired : Clarification, reply);
        else
            Assert.Contains(expectedLeg, ReadCardLines(reply));
        Assert.NotEqual(firstReference, secondReference);
        using var search = JsonDocument.Parse(model.SearchResult!);
        Assert.Equal([firstReference, secondReference], search.RootElement.GetProperty("matchingDeparturesCardReferences").EnumerateArray()
            .Select(card => card.GetString()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EarlierDepartureCardHistory_KeepsOnlyTheTenMostRecentCards(int reference)
    {
        using var model = new ScriptedModel(refreshSelection: true, departureCardsBeforeSelection: 11);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys.Replace("Brecht", "Geel"),
            refreshAfterRequests: 11);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var references = new List<string>();
        for (var card = 1; card <= 11; card++)
            references.Add(CardReference(await PostAsync(client, CardRequest)));
        model.DeparturesCardReference = references[reference - 1];

        var reply = await PostAsync(client, $"Toon de eerste reis van kaart {reference}.");

        if (reference == 1)
            Assert.Equal(CardExpired, reply);
        else
            Assert.Contains("○ Geel", ReadCardLines(reply));

        using var search = JsonDocument.Parse(model.SearchResult!);
        Assert.Equal(references.Skip(1), search.RootElement.GetProperty("matchingDeparturesCardReferences")
            .EnumerateArray().Select(card => card.GetString()));
    }

    [Fact]
    public async Task CardReferenceIsNotReusedAfterRestart()
    {
        using var firstModel = new ScriptedModel(refreshSelection: true);
        await using var firstApp = await StartAsync(firstModel, Journeys);
        using var firstClient = new HttpClient { BaseAddress = new Uri(firstApp.Urls.Single()) };
        var oldReference = CardReference(await PostAsync(firstClient, CardRequest));

        using var newModel = new ScriptedModel(refreshSelection: true);
        await using var newApp = await StartAsync(newModel, RefreshedJourneys);
        using var newClient = new HttpClient { BaseAddress = new Uri(newApp.Urls.Single()) };
        var newReference = CardReference(await PostAsync(newClient, CardRequest));
        newModel.DeparturesCardReference = oldReference;

        Assert.NotEqual(oldReference, newReference);
        Assert.Equal(CardExpired, await PostAsync(newClient, "Toon de eerste reis van de vorige kaart."));
    }

    [Fact]
    public async Task EarlierCardRefreshRetainsImplicitEndOfDayAcrossMidnight()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T23:59:59+01:00"));
        var requests = new List<string>();
        using var model = new ScriptedModel(refreshSelection: true,
            firstDepartAfter: "08:00", refreshDepartAfter: "08:00");
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys, time: clock, requests: requests);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        model.DeparturesCardReference = CardReference(await PostAsync(client, CardRequest));
        clock.Now = clock.Now.AddSeconds(2);

        var reply = await PostAsync(client, "Toon de tweede reis van de vorige kaart.");

        Assert.Contains("Trein 2", ReadCardLines(reply));
        Assert.DoesNotContain("departBefore", requests[1]);
        Assert.Equal("24:00", QueryHelpers.ParseQuery(requests[2])["departBefore"].ToString());
    }

    [Fact]
    public async Task GoneDepartureNoticeIsIncludedInPlainText()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: UpdatedJourneysWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, CardRequest);

        var reply = await PostAsync(client, "Toon de tweede reis in gewone tekst.");

        Assert.Contains(SelectionUnconfirmed, reply);
        Assert.Contains("09:30", reply);
    }

    [Fact]
    public async Task SelectingAnotherDepartureFromTheShownCard_KeepsItsNumbering()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            ReadCardLines(shown));

        var second = await PostAsync(client, CardRequest);
        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "● Lommel", "Trein 2",
            "○ Mol",
            "○ Antwerpen-Centraal",
            "● Overstap: Antwerpen-Centraal",
            "Vervangbus",
            "○ Brugge",
            "● Oostende"
        }, ReadCardLines(second));

        var reply = await PostAsync(client, "Toon de eerste reis van Lommel naar Oostende.");

        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "● Lommel", "Trein 1",
            "○ Brecht",
            "● Oostende"
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData(null, null, false, null)]
    [InlineData("08:00", "08:00:00", false, null)]
    [InlineData("08:00", "08:00", true, null)]
    [InlineData("08:00", "08:00", false, 1)]
    public async Task RefreshingWhenTheShownDepartureIsGone_ShowsUpdatedDeparturesAndAsksAgain(
        string? firstDepartAfter, string? refreshDepartAfter, bool firstDateOmitted, int? refreshLimit)
    {
        using var model = new ScriptedModel(refreshSelection: true,
            firstDepartAfter: firstDepartAfter, refreshDepartAfter: refreshDepartAfter,
            firstDateOmitted: firstDateOmitted, refreshLimit: refreshLimit);
        await using var app = await StartAsync(model, Journeys, refreshedJourneys: UpdatedJourneysWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Vertrektijden",
            ReadCardLines(reply)[1],
            SelectionUnconfirmed,
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:30 → 21/12 13:30 · Overstappen: 0",
            "Kies een reisnummer om het traject te zien."
        }, ReadCardLines(reply));
    }

    [Fact]
    public async Task SelectingSecondOccurrenceOfSameTrip_ShowsThatOccurrence()
    {
        using var model = new ScriptedModel(refreshSelection: true, searchDate: "2026-12-22");
        await using var app = await StartAsync(model, ConsecutiveOccurrences);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("2. Lommel → Oostende · 23/12 01:00 → 23/12 05:00 · Overstappen: 0",
            ReadCardLines(shown));

        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[] { "Lommel → Oostende", "● Lommel", "Trein 410", "○ Brecht", "● Oostende" }, ReadCardLines(reply));
        using var card = JsonDocument.Parse(reply);
        Assert.Equal("23/12 01:00", card.RootElement.GetProperty("body")[1]
            .GetProperty("columns")[0].GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task SelectingALaterBoardingOfTheSameTrip_ShowsOnlyStationsFromThatBoarding()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, RepeatedBoardings);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = ReadCardLines(await PostAsync(client, CardRequest));
        Assert.Contains("2. Lommel → Oostende · 21/12 02:00 → 21/12 05:00 · Overstappen: 0", shown);

        var reply = await PostAsync(client, "Toon de tweede reis van de vorige kaart.");
        Assert.Equal(new[] { "Lommel → Oostende", "● Lommel", "Trein 410", "○ Brecht", "● Oostende" }, ReadCardLines(reply));
        using var card = JsonDocument.Parse(reply);
        Assert.Equal("21/12 02:00", card.RootElement.GetProperty("body")[1]
            .GetProperty("columns")[0].GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task SelectingGoneOccurrence_ShowsUpdatedDeparturesAndAsksAgain()
    {
        using var model = new ScriptedModel(refreshSelection: true, searchDate: "2026-12-22");
        await using var app = await StartAsync(model, ConsecutiveOccurrences, refreshedJourneys: ConsecutiveOccurrencesWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Vertrektijden",
            ReadCardLines(reply)[1],
            SelectionUnconfirmed,
            "1. Lommel → Oostende · 22/12 01:00 → 22/12 05:00 · Overstappen: 0",
            "Kies een reisnummer om het traject te zien."
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData("Toon de tweede reis van Lommel naar Oostende in gewone tekst.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende in platte tekst.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende niet in adaptive cards.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende zonder kaart.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende zonder de kaart.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende, without the card.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende in gewone tekst.", "Deze reis gaat via Antwerpen-Centraal.")]
    public async Task SelectedJourney_PlainTextRequestShowsRouteAsText(string message, string modelReply)
    {
        using var model = new ScriptedModel(cardOnlyReply: modelReply);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var expected = string.Join("\n", new[]
        {
            "Lommel → Oostende",
            "Trein 2 · 21/12 09:00 → 21/12 10:00",
            "Lommel",
            "Mol",
            "Antwerpen-Centraal",
            "Overstap: Antwerpen-Centraal",
            "Vervangbus · 21/12 10:10 → 21/12 13:00",
            "Antwerpen-Centraal",
            "Brugge",
            "Oostende"
        });
        if (modelReply.Length > 0)
            expected += "\n" + modelReply;
        Assert.Equal(expected, await PostAsync(client, message));
    }

    [Theory]
    [InlineData("Toon de gegevens in gewone tekst.")]
    [InlineData("Toon in gewone tekst zonder adaptive cards.")]
    [InlineData("Toon de gegevens niet in adaptive cards.")]
    public async Task TextOnlyRequest_IgnoresModelCardFlag(string message)
    {
        using var model = new ScriptedModel(selectJourney: false, asCard: true);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, message);
        Assert.StartsWith("Vertrektijden\n", reply);
        Assert.Contains("2. Lommel → Oostende", reply);
        Assert.Contains(DepartureAnswer, reply);
    }

    [Fact]
    public async Task FilteredBrowse_ThenPickSearchesWithTheSameFilterAndShowsTheJourney()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, filteredOnly: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, FilteredBrowse))[0]);
        Assert.Equal(new[]
        {
            "Lommel → Oostende", "● Lommel", "Trein 2", "○ Mol", "○ Antwerpen-Centraal",
            "● Overstap: Antwerpen-Centraal", "Vervangbus", "○ Brugge", "● Oostende"
        }, ReadCardLines(await PostAsync(client, PickSecond)));
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task OldSearchCannotShowACardInAnotherTurnOrSession_AndModelJsonIsOnlyText()
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.StartsWith("{", await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
        Assert.StartsWith("Tekst: ", await PostAsync(client, "Hergebruik"));
        Assert.StartsWith("Tekst: ", await PostAsync(client, "Hergebruik", "another-traveller"));
    }

    [Fact]
    public async Task ValidShowJourneyThenInvalidShowJourney_StillShowsTheValidCard()
    {
        using var model = new ScriptedModel(invalidShowAfterValid: true);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende.");

        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "● Lommel",
            "Trein 2",
            "○ Mol",
            "○ Antwerpen-Centraal",
            "● Overstap: Antwerpen-Centraal",
            "Vervangbus",
            "○ Brugge",
            "● Oostende"
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData("{voorbeeld} is geen kaart.")]
    [InlineData("  {\"type\":\"status\",\"value\":\"ok\"}")]
    [InlineData("{\"type\":42}")]
    [InlineData("{\"nested\":{\"type\":\"AdaptiveCard\"}}")]
    public async Task NonCardModelTextStartingWithABrace_IsReturnedUnchanged(string modelReply)
    {
        using var model = new ScriptedModel(modelReply);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(modelReply, await PostAsync(client, "Hallo"));
    }

    [Theory]
    [InlineData("stationNames", "oldStationNames")]
    [InlineData("isBus", "oldIsBus")]
    [InlineData("gtfsTripId", "oldGtfsTripId")]
    [InlineData("serviceDate", "oldServiceDate")]
    [InlineData("boardingStopSequence", "oldBoardingStopSequence")]
    [InlineData("alightingStopSequence", "oldAlightingStopSequence")]
    public async Task MissingLegDetails_DoNotProduceAPartialCard(string property, string oldProperty)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys.Replace(property, oldProperty));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Ik kan het traject niet tonen.", await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
    }

    [Theory]
    [InlineData(false, "Koop een dagticket van Lommel naar Oostende op 21 december 2026 na 08:00.")]
    [InlineData(true, "Koop een dagticket van Lommel naar Oostende op 21 december 2026 na 08:00.")]
    [InlineData(true, "Buy a day ticket from Lommel to Oostende on 21 December 2026 after 08:00.")]
    public async Task Purchase_IsPostedOnceWithBearerAfterExplicitRequestAndLogin(bool loggedIn, string request)
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        if (loggedIn)
            Assert.Contains("ingelogd", await PostAsync(client, "$login user@example.com"));
        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
        var card = await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende, maar koop niets.");
        Assert.Contains("AdaptiveCard", card);
        Assert.Empty(purchases);

        var reply = await PostAsync(client, request);
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        if (!loggedIn)
        {
            Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }

        reply = await PostAsync(client, "Bevestig aankoop");
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.", ReceiptText(reply));
        Assert.False(model.SawPurchaseResult);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.False(model.SawPurchaseResult);
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Lommel", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Oostende", purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
        Assert.True(Guid.TryParse(purchase.RootElement.GetProperty("operationId").GetString(), out _));
    }

    [Fact]
    public async Task Purchase_WithTwoDifferentTimeWindows_AsksForClarificationWithoutBuying()
    {
        using var model = new ScriptedModel(secondPurchaseDepartAfter: "09:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026 na 08:00.");

        Assert.Empty(purchases);
        Assert.Equal("Er is geen ticket gekocht. Voor welke reis wil je een dagticket kopen?", reply);
    }

    [Theory]
    [InlineData("om 08:00 te vertrekken", true)]
    [InlineData("vanaf 08:00 maar voor 08:00", false)]
    [InlineData("tussen 08:00 en 08:00:00", false)]
    [InlineData("om 08:00 te vertrekken maar voor 08:00", false)]
    public async Task Purchase_WithEqualDepartureBounds_RequiresAnExactDeparture(string time, bool buys)
    {
        using var model = new ScriptedModel(exactDeparture: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, exactQuery: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, $"Koop een dagticket van Lommel naar Oostende op 21 december 2026 {time}.");

        if (!buys)
        {
            Assert.Equal(TimeWindow.InvalidTimePrompt, reply);
            Assert.Empty(purchases);
            return;
        }

        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departBefore").GetString());
    }

    [Theory]
    [InlineData(true, "Koop een dagticket van Lommel naar Antwerpen op 21 december 2026.", "Oostende", "2026-12-21")]
    [InlineData(false, "Koop een dagticket van Lommel naar Antwerpen op 21 december 2026.", "Oostende", "2026-12-21")]
    [InlineData(true, "Koop een dagticket van Lommel naar Oostende op 22 december 2026.", "Oostende", "2026-12-21")]
    [InlineData(true, "Koop een dagticket van Lommel naar Oostende op 21 december 2026.", "Oostende", "2026-12-22")]
    [InlineData(true, "Koop een dagticket van Lommel naar Oostende op 22 december.", "Oostende", "2026-12-21")]
    [InlineData(false, "Koop een dagticket van Lommel naar Oostende op 22 december.", "Oostende", "2026-12-21")]
    [InlineData(true, "Koop een dagticket van Lommel naar Oostende op 22 dec.", "Oostende", "2026-12-21")]
    [InlineData(false, "Koop een dagticket van Lommel naar Oostende op 22 dec.", "Oostende", "2026-12-21")]
    [InlineData(true, "Buy a day ticket from Lommel to Antwerpen on 21 December 2026.", "Oostende", "2026-12-21")]
    [InlineData(true, "Buy a day ticket to Antwerpen from Lommel on 21 December 2026.", "Oostende", "2026-12-21")]
    [InlineData(false, "Buy a day ticket to Antwerpen from Lommel on 21 December 2026.", "Oostende", "2026-12-21")]
    public async Task Purchase_WithUnverifiedSelectedSearch_IsNotPostedOrQueuedForLogin(bool loggedIn, string request,
        string searchTo, string searchDate)
    {
        using var model = new ScriptedModel(searchTo: searchTo, searchDate: searchDate);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, request);

        var date = DateOnly.ParseExact(searchDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            .ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        Assert.Equal("Er is geen ticket gekocht. Het gevonden traject is Lommel → Oostende op " + date + ". " +
                     "Geef de juiste vertrek- en aankomststations en de volledige reisdatum op om verder te gaan.", reply);
        Assert.Empty(purchases);
        if (!loggedIn)
        {
            Assert.DoesNotContain("e-mailadres", reply);
            Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }
    }

    [Theory]
    [InlineData(true, "Buy a day ticket.", "Oostende")]
    [InlineData(false, "Buy a day ticket.", "Oostende")]
    [InlineData(true, "Buy a day ticket from Lommel to Brugge on 21 December 2026.", "Brugge-Sint-Pieters")]
    [InlineData(false, "Buy a day ticket from Lommel to Brugge on 21 December 2026.", "Brugge-Sint-Pieters")]
    [InlineData(true, "Buy a day ticket from Lommel to Oostende.", "Oostende")]
    [InlineData(true, "Buy a day ticket on 21 December 2026.", "Oostende")]
    public async Task Purchase_WithIncompleteItinerary_RequiresConfirmation(bool loggedIn, string request, string searchTo)
    {
        using var model = new ScriptedModel(searchTo: searchTo);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, request);
        Assert.Contains($"Lommel → {searchTo}", ReadCardLines(reply));
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(reply));
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        if (!loggedIn)
        {
            Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }

        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal(searchTo, purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
    }

    [Fact]
    public async Task Purchase_WithDestinationFirstWording_AcceptsMatchingSelectedSearch()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Buy a day ticket to Oostende from Lommel on 21 December 2026.");

        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Lommel", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Oostende", purchase.RootElement.GetProperty("to").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_WithTimeRange_RejectsSearchOutsideRange(bool loggedIn)
    {
        using var model = new ScriptedModel(departBeforeFilter: "08:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket tussen 09:00 en 10:00.");

        Assert.Equal(TimeWindow.InvalidTimePrompt, reply);
        Assert.Empty(purchases);
        if (!loggedIn)
        {
            Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }
    }

    [Theory]
    [InlineData("Koop een dagticket tussen 09:00 en 10:00.")]
    [InlineData("Koop een dagticket van Lommel naar Oostende tussen 09:00 en 10:00.")]
    [InlineData("Buy a day ticket to Oostende from Lommel between 09:00 and 10:00.")]
    public async Task Purchase_WithTimeRange_SendsBothBoundsForMatchingSearch(string request)
    {
        using var model = new ScriptedModel(departAfterFilter: "09:00", departBeforeFilter: "10:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Empty(purchases);
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("09:00", purchase.RootElement.GetProperty("departAfter").GetString());
        Assert.Equal("10:00", purchase.RootElement.GetProperty("departBefore").GetString());
    }

    [Theory]
    [InlineData(true, "Koop een dagticket na 9 uur.")]
    [InlineData(false, "Koop een dagticket na 9 uur.")]
    [InlineData(true, "Buy a day ticket arriving between 09:00 and 10:00.")]
    [InlineData(false, "Buy a day ticket arriving between 09:00 and 10:00.")]
    public async Task Purchase_WithUnverifiedTime_IsNotPostedOrQueuedForLogin(bool loggedIn, string request)
    {
        using var model = new ScriptedModel(departAfterFilter: "08:00", departBeforeFilter: "09:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        Assert.Equal(TimeWindow.InvalidTimePrompt, await PostAsync(client, request));
        if (!loggedIn)
            Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_WithMatchingArrivalRange_SendsBothArrivalBounds()
    {
        using var model = new ScriptedModel(arriveAfterFilter: "12:00", arriveBeforeFilter: "13:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client,
            "Buy a day ticket from Lommel to Oostende on 21 December 2026 arriving between 12:00 and 13:00.");

        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("12:00", purchase.RootElement.GetProperty("arriveAfter").GetString());
        Assert.Equal("13:00", purchase.RootElement.GetProperty("arriveBefore").GetString());
        Assert.False(purchase.RootElement.TryGetProperty("departAfter", out _));
    }

    [Theory]
    [InlineData("before", "08:00:00", null, false)]
    [InlineData("before", "08:00:00", "08:00", false)]
    [InlineData("before", "07:59:59", null, true)]
    [InlineData("by", "08:00:00", null, true)]
    [InlineData("at", "08:00:00", "08:00", true)]
    public async Task Purchase_RespectsTheRequestedArrivalCutoff(string wording, string arrival, string? lower, bool buys)
    {
        using var model = new ScriptedModel(arriveAfterFilter: lower, arriveBeforeFilter: "08:00");
        var purchases = new List<string>();
        var journeys = ConsecutiveOccurrencesWithoutSecond.Replace("2026-12-22", "2026-12-21")
            .Replace("T05:00:00", $"T{arrival}");
        await using var app = await StartAsync(model, journeys, purchases,
            emptyQuery: arrival == "08:00:00" ? "arriveBefore=07:59:59" : null);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client,
            $"Buy a day ticket from Lommel to Oostende on 21 December 2026 arriving {wording} 08:00.");

        if (!buys)
        {
            Assert.Empty(purchases);
            return;
        }

        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal(wording == "before" ? "07:59:59" : "08:00",
            purchase.RootElement.GetProperty("arriveBefore").GetString());
        if (lower is not null)
            Assert.Equal(lower, purchase.RootElement.GetProperty("arriveAfter").GetString());
    }

    [Fact]
    public async Task IndirectPurchase_ReplacesPendingOfferWithTheNewTimeWindow()
    {
        using var model = new ScriptedModel(proposeIfNeeded: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var firstOffer = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026.");
        Assert.Contains("Wil je dit dagticket kopen?", firstOffer);
        Assert.DoesNotContain("08:00", firstOffer);

        var replacement = await PostAsync(client, IndirectPurchase);
        Assert.Contains("08:00", replacement);
        Assert.Contains("Wil je dit dagticket kopen?", replacement);
        Assert.Empty(purchases);

        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
    }

    [Theory]
    [InlineData(true, ConditionalPurchase, false)]
    [InlineData(false, ConditionalPurchase, false)]
    [InlineData(true, IndirectPurchase, true)]
    public async Task NonDirectPurchase_RequiresConfirmationOfTheShownItinerary(bool loggedIn, string request, bool proposeIfNeeded)
    {
        using var model = new ScriptedModel(departAfterFilter: "08:00", proposeIfNeeded: proposeIfNeeded);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, request);

        Assert.Empty(purchases);
        Assert.Contains("Lommel → Oostende", ReadCardLines(reply));
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(reply));
        Assert.Contains("08:00", reply);
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        if (!loggedIn)
        {
            Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }

        Assert.DoesNotContain("gekocht:", await PostAsync(client, "Bevestig aankoop", "another-traveller"));
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Lommel", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Oostende", purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
        await PostAsync(client, "Bevestig aankoop");
        Assert.Single(purchases);
    }

    [Theory]
    [InlineData("Ik wil het", "Ik wil het kopen")]
    [InlineData("Koop het", "Ik bevestig")]
    [InlineData("Buy it", "I confirm")]
    [InlineData("Koop het", "Ja hoor, doe maar.")]
    [InlineData("ik wil deze kopen", "Ja hoor, doe maar.")]
    public async Task PurchaseFollowUpAfterSelectingAJourney_UsesTheDisplayedRoute(string request, string confirmation)
    {
        using var model = new ScriptedModel(selectJourney: false);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));
        Assert.Contains("Trein 2", ReadCardLines(await PostAsync(client, "2")));

        var proposal = await PostAsync(client, request);

        Assert.Contains("Lommel → Oostende", ReadCardLines(proposal));
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(proposal));
        Assert.Equal("Wil je dit dagticket kopen?", ReadCardLines(proposal)[^1]);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, confirmation)));
        Assert.DoesNotContain("gekocht:", await PostAsync(client, confirmation));
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Koop het dan"));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("Lommel", purchase.RootElement.GetProperty("from").GetString());
        Assert.Equal("Oostende", purchase.RootElement.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", purchase.RootElement.GetProperty("date").GetString());
    }

    [Fact]
    public async Task OvernightDepartures_ProposalUsesDisplayedDateWithoutSearchBounds()
    {
        using var model = new ScriptedModel(selectJourney: false, firstDepartAfter: "24:00");
        var overnight = Journeys.Replace("2026-12-21T", "2026-12-22T");
        await using var app = await StartAsync(model, overnight);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("22/12", string.Join(" ", ReadCardLines(await PostAsync(client, CardRequest))));
        var proposal = await PostAsync(client, "Koop het");
        Assert.Contains("22/12/2026", proposal);
        Assert.DoesNotContain("24:00", proposal);
    }

    [Fact]
    public async Task DeparturesOnDifferentDates_RequireSelectionBeforeProposal()
    {
        using var model = new ScriptedModel(selectJourney: false, searchDate: "2026-12-22");
        await using var app = await StartAsync(model, ConsecutiveOccurrences);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        Assert.Equal("Kies een reisnummer om een ticket te kopen.", await PostAsync(client, "Koop het"));
        Assert.Contains("Trein 410", ReadCardLines(await PostAsync(client, "2")));
        Assert.Contains("23/12/2026", await PostAsync(client, "Koop het"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NumberedSelection_EmptyRefreshClearsCandidateButFailureKeepsIt(bool empty)
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys,
            refreshedJourneys: empty ? """{"total":0,"journeys":[]}""" : "service unavailable");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var selection = await PostAsync(client, "2");
        Assert.Contains(empty ? "geen passende vertrektijden" : "Probeer het opnieuw", selection);
        var reply = await PostAsync(client, "Koop het");
        if (empty)
            Assert.Equal(TicketPurchase.OptInPrompt, reply);
        else
            Assert.Contains("Lommel → Oostende", ReadCardLines(reply));
    }

    [Fact]
    public async Task PurchaseFollowUpAfterGreeting_UsesTheLastDeparturesRouteAndDate()
    {
        using var model = new ScriptedModel(selectJourney: false);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));
        await PostAsync(client, "Hoi?");

        var proposal = await PostAsync(client, "Ah ok, ik will die ticket van maandag.");

        Assert.Contains("Lommel → Oostende", ReadCardLines(proposal));
        Assert.Contains("Reisdatum: 21/12/2026", ReadCardLines(proposal));
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, @"Yes\")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task PurchaseProposal_AmbiguousReplyDoesNotBuyAndDecliningClearsTheProposal()
    {
        using var model = new ScriptedModel(selectJourney: false);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, CardRequest);
        await PostAsync(client, "2");
        var proposal = await PostAsync(client, "Koop het");

        Assert.Equal(proposal, await PostAsync(client, "Misschien, ik weet het nog niet."));
        Assert.DoesNotContain("gekocht:", await PostAsync(client, "Nee bedankt, laat maar."));
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Ik bevestig"));
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task BuyIt_ConfirmsTheSameProposalAfterADayTicketQuestion()
    {
        using var model = new ScriptedModel(departAfterFilter: "08:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, ConditionalPurchase));

        var answer = await PostAsync(client, "De ticket die ik net wou kopen. Is dat een dagticket?");

        Assert.Contains("Lommel → Oostende", answer);
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Koop het")));
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Koop het"));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("08:00", purchase.RootElement.GetProperty("departAfter").GetString());
    }

    [Fact]
    public async Task CancelledProposal_CannotBeConfirmedOrReplayedAtLogin()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, ConditionalPurchase));
        await PostAsync(client, "$cancel");
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Koop het"));
        Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingPurchase_LoginNeverReplaysThePurchaseAndRequiresFreshApproval(bool interrupted)
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Wil je dit dagticket kopen?",
            await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026."));
        if (interrupted)
            await PostAsync(client, "Cancel the purchase. Do not buy the ticket.");
        else
            Assert.Contains("e-mailadres", await PostAsync(client, "Bevestig aankoop"));

        var reply = await PostAsync(client, "$login user@example.com");
        Assert.Empty(purchases);
        if (interrupted)
        {
            Assert.Equal("Je bent ingelogd.", reply);
            Assert.Empty(purchases);
        }
        else
        {
            Assert.Contains("Wil je dit dagticket kopen?", reply);
            Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
            Assert.Single(purchases);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_WithSearchTruncatingExactSeconds_IsNotPostedOrQueuedForLogin(bool loggedIn)
    {
        using var model = new ScriptedModel(departAfterFilter: "09:00", departBeforeFilter: "09:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client,
            "Koop een dagticket van Lommel naar Oostende op 21 december 2026 om 09:00:30 te vertrekken.");

        Assert.Equal(TimeWindow.InvalidTimePrompt, reply);
        Assert.Empty(purchases);
        if (!loggedIn)
        {
            Assert.DoesNotContain("e-mailadres", reply);
            Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }
    }

    [Theory]
    [InlineData(true, "09:90")]
    [InlineData(false, "09:90")]
    [InlineData(true, "09:00:300")]
    [InlineData(false, "09:00:300")]
    public async Task Purchase_WithInvalidStatedTime_IsNotPostedOrQueuedForLogin(bool loggedIn, string time)
    {
        using var model = new ScriptedModel(departAfterFilter: "09:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client,
            $"Koop een dagticket van Lommel naar Oostende op 21 december 2026 na {time}.");

        Assert.Empty(purchases);
        Assert.Equal(TimeWindow.InvalidTimePrompt, reply);
        if (!loggedIn)
        {
            Assert.DoesNotContain("e-mailadres", reply);
            Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
            Assert.Empty(purchases);
        }
    }

    [Fact]
    public async Task Purchase_WithExactDepartureSeconds_SendsBothBoundsAndBuys()
    {
        using var model = new ScriptedModel(departAfterFilter: "09:00:30", departBeforeFilter: "09:00:30");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client,
            "Koop een dagticket van Lommel naar Oostende op 21 december 2026 om 09:00:30 te vertrekken.");

        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        using var purchase = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("09:00:30", purchase.RootElement.GetProperty("departAfter").GetString());
        Assert.Equal("09:00:30", purchase.RootElement.GetProperty("departBefore").GetString());
    }

    [Theory]
    [InlineData("Welke reizen vertrekken er na 08:00?")]
    [InlineData("Ik zou graag een dagticket kopen.")]
    [InlineData("Koop een dagticket nog niet.")]
    [InlineData("Koop een dagticket, wacht daarmee.")]
    [InlineData("Buy a day ticket, just kidding.")]
    [InlineData("Koop een dagticket of bekijk ik beter eerst de opties?")]
    [InlineData("Koop een dagticket zodra ik bevestig.")]
    [InlineData("Koop een dagticket wanneer je mijn bevestiging krijgt.")]
    [InlineData("Koop een dagticket nadat ik goedkeuring geef.")]
    [InlineData("Buy a day ticket once I confirm.")]
    [InlineData("Buy a day ticket when I approve it.")]
    public async Task StrayBuyWithoutPreview_CannotWriteOrClaimAPurchase(string input)
    {
        using var model = new ScriptedModel(strayBuy: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, input);
        Assert.Empty(purchases);
        Assert.Equal(TicketPurchase.OptInPrompt, reply);
    }

    [Theory]
    [InlineData("Waar stopt de trein?", "Vertrektijden")]
    [InlineData("Koop een dagticket en geef de tussenstops.", "Vertrektijden")]
    [InlineData(PurchaseWithSelection, "Lommel → Oostende")]
    [InlineData("Koop een dagticket van Lommel naar Oostende op 21 december 2026.", null)]
    public async Task Cards_DoNotAuthorizePurchaseOrReplaceItsReceipt(string input, string? cardTitle)
    {
        using var model = new ScriptedModel(asCard: true, strayBuy: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, input);
        if (cardTitle is not null)
        {
            Assert.Empty(purchases);
            Assert.Equal(cardTitle, ReadCardLines(reply)[0]);
            Assert.DoesNotContain("Dagticket ticket-1 gekocht.", reply);
        }
        else
        {
            Assert.Contains("Wil je dit dagticket kopen?", reply);
            Assert.Empty(purchases);
            Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
                ReceiptText(await PostAsync(client, "Bevestig aankoop")));
            Assert.Single(purchases);
        }
    }

    [Fact]
    public async Task Purchase_WithArrivalTime_CannotUseDepartureOnlySearch()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket om 08:00 aan te komen.");

        Assert.Empty(purchases);
        Assert.Equal(TimeWindow.InvalidTimePrompt, reply);
    }

    [Fact]
    public async Task Purchase_WithAmbiguousExactTime_AsksForClarificationWithoutBuying()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket om 08:00.");

        Assert.Equal(TimeWindow.AmbiguousDirectionPrompt, reply);
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_TimeClarificationKeepsTheOriginalRoute()
    {
        using var model = new ScriptedModel(exactDeparture: true);
        var purchases = new List<string>();
        var searches = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, requests: searches);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(TimeWindow.AmbiguousDirectionPrompt, await PostAsync(client, AmbiguousTimePurchase));
        Assert.Empty(searches);

        var reply = await PostAsync(client, ClarifiedDeparture);

        var availability = QueryHelpers.ParseQuery(Assert.Single(searches));
        Assert.Equal("Lommel", availability["from"].ToString());
        Assert.Equal("Oostende", availability["to"].ToString());
        Assert.Equal("2026-12-21", availability["date"].ToString());
        Assert.Equal("08:00", availability["departAfter"].ToString());
        Assert.Equal("08:00", availability["departBefore"].ToString());
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        Assert.Empty(purchases);
    }

    [Fact]
    public async Task Purchase_WithNoMatchingDeparturesOffersAlternativesWithoutBuying()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, noLateDepartures: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.",
            await PostAsync(client, "Koop een dagticket na 08:00."));
        Assert.Empty(purchases);

        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "Koop het dagticket voor vroeger."));
        Assert.Empty(purchases);
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Purchase_AfterUnrelatedEmptyLateSearch_StillBuysSuccessfulEarlySearch()
    {
        using var model = new ScriptedModel(unrelatedEmptySearch: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, emptyAfter23: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("Wil je dit dagticket kopen?",
            await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026 na 08:00."));
        Assert.Empty(purchases);
        Assert.Equal("Dagticket ticket-1 gekocht: Lommel → Oostende op 21/12/2026.",
            ReceiptText(await PostAsync(client, "Bevestig aankoop")));

        using var body = JsonDocument.Parse(Assert.Single(purchases));
        Assert.Equal("08:00", body.RootElement.GetProperty("departAfter").GetString());
    }

    [Fact]
    public async Task Purchase_AfterBroaderSearchStartedBeforeRequestedWindow_RequiresFreshConsent()
    {
        using var model = new ScriptedModel(
            firstSearchFilter: ("departAfter", "08:00"),
            retrySearchFilter: ("departAfter", "23:00"),
            buyFromFirstSearchAfterRetry: true);
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, emptyQuery: "departAfter=23:00");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.",
            await PostAsync(client, "Koop een dagticket na 23:00."));
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData("departAfter", "23:00", "departAfter", "08:00")]
    [InlineData("departBefore", "07:00", null, null)]
    [InlineData("arriveAfter", "22:00", "departAfter", "08:00")]
    [InlineData("arriveBefore", "07:00", "arriveBefore", "08:00")]
    public async Task Purchase_AfterFailedWindowAndBroaderSearch_RequiresFreshConsent(
        string failedFilter, string failedValue, string? retryFilter, string? retryValue)
    {
        using var model = new ScriptedModel(
            firstSearchFilter: (failedFilter, failedValue),
            retrySearchFilter: retryFilter is null ? null : (retryFilter, retryValue!));
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases,
            emptyQuery: $"{failedFilter}={failedValue}");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal("Geen reizen na die tijd. Wil je vroeger vertrekken? Zeg dan ‘Koop het dagticket voor vroeger’.",
            await PostAsync(client, "Koop een dagticket van Lommel naar Oostende."));
        Assert.Empty(purchases);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.UnprocessableEntity, "no-journey", "Er is geen ticket gekocht: er rijdt geen treinverbinding tussen deze stations op die datum.")]
    [InlineData(false, HttpStatusCode.UnprocessableEntity, "unknown-station", "Er is geen ticket gekocht: een van de stations is onbekend.")]
    [InlineData(true, HttpStatusCode.InternalServerError, "server-error", "De ticketdienst kon de aankoop niet bevestigen. Het ticket is mogelijk wel gekocht; koop het niet opnieuw zonder dit te controleren. Gebruik $retry om dezelfde aankoop opnieuw op te vragen.")]
    [InlineData(true, HttpStatusCode.Created, "bad-receipt", "De ticketdienst bevestigde de aankoop, maar stuurde geen bruikbaar aankoopbewijs. Koop het ticket niet opnieuw zonder dit te controleren. Gebruik $retry om dezelfde aankoop opnieuw op te vragen.")]
    public async Task PurchaseErrors_ReturnDutchTextWithoutSendingRawResultsToTheModel(bool loggedIn,
        HttpStatusCode status, string problem, string expected)
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases,
            purchaseResponse: (status, $$"""{"title":"{{problem}}","detail":"private-ticket-result"}"""));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (loggedIn)
            await PostAsync(client, "$login user@example.com");

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026.");
        Assert.Contains("Wil je dit dagticket kopen?", reply);
        if (!loggedIn)
            Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "$login user@example.com"));
        Assert.Empty(purchases);
        Assert.Equal(expected, await PostAsync(client, "Bevestig aankoop"));
        Assert.Single(purchases);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.False(model.SawPurchaseResult);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    public async Task Purchase_WithLostReceipt_RetriesTheSamePayloadOnlyForTheOriginalAccount(HttpStatusCode? retryStatus)
    {
        const string request = "Buy a day ticket from Lommel to Oostende on 21 December 2026 after 08:00.";
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        HttpStatusCode[] purchaseFailures = retryStatus is { } status
            ? [HttpStatusCode.BadGateway, status]
            : [HttpStatusCode.BadGateway];
        await using var app = await StartAsync(model, Journeys, purchases, purchaseFailures: purchaseFailures);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));
        await PostAsync(client, "$logout");
        await PostAsync(client, "$login other@example.com");
        await PostAsync(client, "$retry");
        Assert.Single(purchases);

        await PostAsync(client, "$login user@example.com");
        Assert.Single(purchases);
        if (retryStatus is not null)
            Assert.Contains("$retry", await PostAsync(client, "$retry"));

        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "$retry")));
        var attempts = purchaseFailures.Length + 1;
        Assert.Equal(attempts, purchases.Count);
        Assert.All(purchases, payload => Assert.Equal(purchases[0], payload));

        await PostAsync(client, "$retry");
        Assert.Equal(attempts, purchases.Count);
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop")));
        Assert.Equal(attempts + 1, purchases.Count);
        using var first = JsonDocument.Parse(purchases[0]);
        using var newPurchase = JsonDocument.Parse(purchases[^1]);
        Assert.NotEqual(first.RootElement.GetProperty("operationId").GetGuid(),
            newPurchase.RootElement.GetProperty("operationId").GetGuid());
    }

    [Fact]
    public async Task Purchase_InitialTimeout_RetriesWithTheSamePayload()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, purchaseFailures: [HttpStatusCode.RequestTimeout]);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Contains("Wil je dit dagticket kopen?",
            await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026."));
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "$retry")));
        Assert.Equal(2, purchases.Count);
        Assert.Equal(purchases[0], purchases[1]);
    }

    [Fact]
    public async Task Clear_KeepsAnUnresolvedPurchaseRecoverableOnlyByItsBuyer()
    {
        const string request = "Buy a day ticket from Lommel to Oostende on 21 December 2026 after 08:00.";
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases,
            purchaseFailures: [HttpStatusCode.BadGateway], environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));

        Assert.Equal("Je chatsessie is gewist.", await PostAsync(client, "$clear"));
        Assert.Equal(AgentChatService.LoginPrompt, await PostAsync(client, "$retry"));
        await PostAsync(client, "$login other@example.com");
        Assert.StartsWith("Er is geen aankoop", await PostAsync(client, "$retry"));

        Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Contains("$retry", await PostAsync(client, "Bevestig aankoop"));
        var originalPurchase = Assert.Single(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "$retry")));
        Assert.Equal([originalPurchase, originalPurchase], purchases);
    }

    [Theory]
    [InlineData("Development", "Je chatsessie is gewist.", "Geef je e-mailadres")]
    [InlineData("Production", "Onbekend commando.", "Er is geen aankoop")]
    public async Task Clear_ResetsOnlyTheCurrentSessionInDevelopment(string environmentName, string clearReply, string retryReply)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys, purchases: [], environmentName: environmentName);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");
        await PostAsync(client, "$login other@example.com", "other");

        var reply = await PostAsync(client, "$clear");
        Assert.StartsWith(clearReply, reply);
        if (environmentName == "Production")
            Assert.Equal(await PostAsync(client, "$unknown"), reply);

        Assert.StartsWith(retryReply, await PostAsync(client, "$retry"));
        Assert.StartsWith("Er is geen aankoop", await PostAsync(client, "$retry", "other"));
    }

    [Fact]
    public async Task Clear_DropsConversationHistoryOnlyForTheCurrentSession()
    {
        using var model = new ScriptedModel();
        var requests = new List<string>();
        await using var app = await StartAsync(model, Journeys, requests: requests, environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, FilteredBrowse);
        await PostAsync(client, FilteredBrowse, "other");

        await PostAsync(client, "$clear");

        await PostAsync(client, PickSecond);
        Assert.DoesNotContain("departAfter=", requests[^1]);
        await PostAsync(client, PickSecond, "other");
        Assert.Contains("departAfter=08:00", Uri.UnescapeDataString(requests[^1]));
    }

    [Fact]
    public async Task Clear_ExpiresSavedDepartureCardsOnlyForTheCurrentSession()
    {
        const string selection = "Toon de eerste reis van de vorige kaart.";
        using var model = new ScriptedModel(refreshSelection: true, departureCardsBeforeSelection: 2);
        await using var app = await StartAsync(model, Journeys, environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var reference = CardReference(await PostAsync(client, CardRequest));
        var otherReference = CardReference(await PostAsync(client, CardRequest, "other"));

        await PostAsync(client, "$clear");

        model.DeparturesCardReference = reference;
        Assert.Equal(CardExpired, await PostAsync(client, selection));
        model.DeparturesCardReference = otherReference;
        Assert.Contains("Trein 1", ReadCardLines(await PostAsync(client, selection, "other")));
    }

    [Fact]
    public async Task Clear_DropsThePurchaseProposalOnlyForTheCurrentSession()
    {
        using var model = new ScriptedModel(departAfterFilter: "08:00");
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com", "other");
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, ConditionalPurchase));
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, ConditionalPurchase, "other"));

        await PostAsync(client, "$clear");

        Assert.Equal(TicketPurchase.OptInPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop", "other")));
        Assert.Single(purchases);
    }

    [Fact]
    public async Task Clear_DropsThePendingPurchaseAndEmailPromptOnlyForTheCurrentSession()
    {
        const string request = "Koop een dagticket van Lommel naar Oostende op 21 december 2026.";
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, environmentName: "Development");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request));
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, request, "other"));
        Assert.Equal(AgentChatService.LoginPrompt, await PostAsync(client, "Bevestig aankoop"));
        Assert.Equal(AgentChatService.LoginPrompt, await PostAsync(client, "Bevestig aankoop", "other"));

        await PostAsync(client, "$clear");

        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.Equal("Je bent ingelogd.", await PostAsync(client, "$login user@example.com"));
        Assert.Empty(purchases);
        Assert.Contains("Wil je dit dagticket kopen?", await PostAsync(client, "user@example.com", "other"));
        Assert.Empty(purchases);
        Assert.StartsWith("Dagticket ticket-1 gekocht:", ReceiptText(await PostAsync(client, "Bevestig aankoop", "other")));
        Assert.Single(purchases);
    }

    private static string ReceiptText(string reply)
    {
        var lines = ReadCardLines(reply);
        return $"Dagticket {lines[2]["Ticket-ID: ".Length..]} gekocht: {lines[3]} op {lines[4]["Reisdatum: ".Length..]}.";
    }

    private static string CardReference(string reply) => ReadCardLines(reply)[1]["Kaart ".Length..];

    private static async Task<WebApplication> StartAsync(ScriptedModel model, string journeys,
        List<string>? purchases = null, bool noLateDepartures = false,
        (HttpStatusCode Status, string Body)? purchaseResponse = null, bool filteredOnly = false,
        bool emptyAfter23 = false, string? emptyQuery = null, string? refreshedJourneys = null,
        bool exactQuery = false, IReadOnlyList<HttpStatusCode>? purchaseFailures = null, int refreshAfterRequests = 1, TimeProvider? time = null, List<string>? requests = null,
        string? environmentName = null, string? tickets = null, string? purchaseAccount = null,
        HttpStatusCode? ticketChangeStatus = null, string? stationDetails = null, Func<string>? currentTickets = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddChatControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddTicketServiceChatbot();
        builder.Services.AddSingleton<TimeProvider>(time ?? new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T10:00:00+01:00")));
        builder.Services.AddSingleton<IChatClient>(model);
        builder.Services.AddSingleton(new HttpClient(new TimetableBackend(journeys, purchases, noLateDepartures,
            purchaseResponse, filteredOnly, emptyAfter23, emptyQuery, refreshedJourneys, exactQuery, purchaseFailures,
            refreshAfterRequests, requests, tickets, purchaseAccount, ticketChangeStatus, stationDetails, currentTickets))
        {
            BaseAddress = new Uri("http://timetable")
        });
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static async Task<string> PostAsync(HttpClient client, string message, string sessionId = "traveller")
    {
        using var response = await client.PostAsJsonAsync("/api/chat", new { sessionId, message });
        response.EnsureSuccessStatusCode();
        using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return envelope.RootElement.GetProperty("reply").GetString()!;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TimetableBackend(string journeys, List<string>? purchases, bool noLateDepartures,
        (HttpStatusCode Status, string Body)? purchaseResponse, bool filteredOnly, bool emptyAfter23,
        string? emptyQuery, string? refreshedJourneys, bool exactQuery, IReadOnlyList<HttpStatusCode>? purchaseFailures,
        int refreshAfterRequests, List<string>? requests, string? tickets, string? purchaseAccount,
        HttpStatusCode? ticketChangeStatus, string? stationDetails, Func<string>? currentTickets) : HttpMessageHandler
    {
        private int _requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string accountId = "019b3f2a-1111-7000-8000-000000000001";
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/stations":
                    Assert.Equal(HttpMethod.Get, request.Method);
                    var station = QueryHelpers.ParseQuery(request.RequestUri.Query)["query"].ToString();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(station switch
                        {
                            "Brussel" => """[{"name":"Brussel-Centraal"},{"name":"Brussel-Noord"}]""",
                            "Brugge" => """[{"name":"Brugge-Sint-Pieters"}]""",
                            "Antwerpen-Luchtbal" => """[{"name":"Antwerpen-Luchtbal"}]""",
                            "Antwerpen" => """
                                [{"name":"Antwerpen-Zuid"},{"name":"Antwerpen-Centraal"},
                                 {"name":"Antwerpen-Berchem"},{"name":"Antwerpen-Luchtbal"}]
                                """,
                            _ => throw new InvalidOperationException("Unexpected station request: " + station)
                        })
                    };
                case "/api/stations/details":
                    Assert.Contains("station=Antwerpen-Luchtbal", request.RequestUri.Query);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(stationDetails ?? """
                            {"name":"Antwerpen-Luchtbal","photo":{"imageUrl":"https://example.com/station.png"},
                             "departures":[{"departure":"2026-12-22T00:20:00","trainNumber":"1234","destination":"Essen"}],
                             "hasMoreDepartures":false,"estimatedNeighbours":["Antwerpen-Centraal","Noorderkempen"],
                             "departureCoverage":"full"}
                            """)
                    };
                case "/api/journeys":
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Null(request.Headers.Authorization);
                    requests?.Add(request.RequestUri.Query);
                    var query = Uri.UnescapeDataString(request.RequestUri.Query);
                    var filtered = query.Contains("departAfter");
                    if (filteredOnly)
                        Assert.Contains("departAfter=08:00", query);
                    if (exactQuery)
                        Assert.Contains("departAfter=08:00&departBefore=08:00", query);
                    var empty = filtered && noLateDepartures || emptyAfter23 && query.Contains("departAfter=23:00") ||
                        emptyQuery is not null && query.Contains(emptyQuery);
                    var useRefreshed = _requests++ >= refreshAfterRequests && refreshedJourneys is not null;
                    var body = empty ? """{"total":0,"journeys":[]}"""
                        : useRefreshed ? refreshedJourneys! : journeys;
                    var limit = int.Parse(QueryHelpers.ParseQuery(request.RequestUri.Query)["limit"].ToString());
                    try
                    {
                        using var response = JsonDocument.Parse(body);
                        if (response.RootElement.ValueKind == JsonValueKind.Object &&
                            response.RootElement.TryGetProperty("journeys", out var results) &&
                            results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > limit)
                            body = JsonSerializer.Serialize(new
                            {
                                total = response.RootElement.GetProperty("total").GetInt32(),
                                journeys = results.EnumerateArray().Take(limit)
                            });
                    }
                    catch (JsonException)
                    {
                        // Return malformed fixtures as-is so the bot handles them.
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
                case "/api/accounts/login" when purchases is not null:
                    var login = await request.Content!.ReadAsStringAsync(cancellationToken);
                    var buyer = login.Contains("other@example.com") ? "019b3f2a-1111-7000-8000-000000000002" : accountId;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent($$"""{"accountId":"{{buyer}}"}""") };
                case "/api/tickets/019b3f2a-1111-7000-8000-000000000099" when ticketChangeStatus is { } changeStatus:
                    Assert.Equal(HttpMethod.Patch, request.Method);
                    Assert.Equal("Bearer " + accountId, request.Headers.Authorization?.ToString());
                    return new HttpResponseMessage(changeStatus)
                    {
                        Content = new StringContent(changeStatus == HttpStatusCode.OK
                            ? """{"id":"019b3f2a-1111-7000-8000-000000000099","from":"Lommel","to":"Mol","date":"2026-12-28","revision":1}"""
                            : """{"title":"ticket-changed","detail":"The ticket changed before the request was applied."}""")
                    };
                case "/api/tickets" when purchases is not null:
                    if (request.Method == HttpMethod.Get)
                    {
                        var bearer = request.Headers.Authorization?.ToString();
                        if (bearer == "Bearer 019b3f2a-1111-7000-8000-000000000002")
                            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
                        Assert.Equal("Bearer " + accountId, bearer);
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(currentTickets?.Invoke() ?? tickets ?? """[{"id":"019b3f2a-1111-7000-8000-000000000099","from":"Lommel","to":"Mol","date":"2026-12-21"}]""") };
                    }
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("Bearer " + (purchaseAccount ?? accountId), request.Headers.Authorization?.ToString());
                    purchases.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                    if (purchaseFailures is not null && purchases.Count <= purchaseFailures.Count)
                    {
                        var status = purchaseFailures[purchases.Count - 1];
                        return new HttpResponseMessage(status)
                        {
                            Content = new StringContent(status == HttpStatusCode.Unauthorized
                                ? """{"title":"unknown-account"}""" : "{}")
                        };
                    }
                    if (purchaseResponse is { } result)
                        return new HttpResponseMessage(result.Status) { Content = new StringContent(result.Body) };
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    { Content = new StringContent("""{"id":"ticket-1","from":"Lommel","to":"Oostende","date":"2026-12-21"}""") };
                default:
                    throw new InvalidOperationException("Unexpected backend request: " + request.RequestUri);
            }
        }
    }

    private sealed class ScriptedModel(string greeting = "Hallo!", string cardOnlyReply = "",
        bool selectJourney = true, bool? asCard = null, bool searchTwice = false, bool strayBuy = false,
        bool invalidShowAfterValid = false, bool unrelatedEmptySearch = false,
        (string Name, string Value)? firstSearchFilter = null,
        (string Name, string Value)? retrySearchFilter = null,
        bool buyFromFirstSearchAfterRetry = false, bool refreshSelection = false, bool exactDeparture = false,
        string searchTo = "Oostende", string searchDate = "2026-12-21",
        string? departAfterFilter = null, string? departBeforeFilter = null,
        string? arriveAfterFilter = null, string? arriveBeforeFilter = null, bool proposeIfNeeded = false,
        int? refreshLimit = null, int? firstLimit = null,
        string? firstDepartAfter = null, string? refreshDepartAfter = null, bool firstDateOmitted = false,
        bool lowercaseRefresh = false, int departureCardsBeforeSelection = 1,
        string? secondPurchaseDepartAfter = null, bool listTickets = false, bool blankTicketJourneyReply = false,
        bool changeTicket = false, bool failChangeTurn = false, string? purchaseDateChange = null,
        string? purchaseDestinationChange = null, string? amendedDestination = null,
        bool purchaseStationClarification = false, bool numberedStationClarification = false,
        string clarifiedFrom = "Brussel-Noord", string? purchaseOriginChange = null, string? amendedOrigin = null) : IChatClient
    {
        private string? _searchId;
        private int _refreshSearches;

        public string? SearchResult { get; private set; }
        public bool SawPurchaseResult { get; private set; }
        public bool SawTicketDetails { get; private set; }
        public string? DeparturesCardReference { get; set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var last = messages.Last();
            if (messages.First().Role == ChatRole.System &&
                messages.First().Text.StartsWith("Classificeer het antwoord op de aankoopvraag", StringComparison.Ordinal))
            {
                Assert.Equal(ChatToolMode.None, options?.ToolMode);
                return Respond(new TextContent(last.Text switch
                {
                    PurchaseDateCorrection or ChosenStation or ClarifiedDeparture or "Brussel-Noord, liever na 08:00." => "request",
                    "Mol." when purchaseOriginChange is not null || purchaseDestinationChange is not null => "request",
                    "Brussel-Noord, zonder tijdsbeperking." => "change",
                    _ => "other"
                }));
            }
            if (messages.First().Role == ChatRole.System &&
                messages.First().Text.StartsWith("Classificeer of de reiziger", StringComparison.Ordinal))
                return Respond(new TextContent(last.Text is "Mijn tickets" or "Show tickets" or "Toon mijn treinkaartjes" ? "list" : "other"));
            if (messages.First().Role == ChatRole.System &&
                messages.First().Text.StartsWith("Classificeer het antwoord van de reiziger", StringComparison.Ordinal))
            {
                Assert.Equal(ChatToolMode.None, options?.ToolMode);
                Assert.True(options?.Tools is null or { Count: 0 });
                var context = messages.ElementAt(1).Text;
                if (context.StartsWith("Zojuist getoond traject:", StringComparison.Ordinal))
                {
                    return Respond(new TextContent(last.Text switch
                    {
                        "Ik wil het" or "Koop het" or "Buy it" or "ik wil deze kopen" or
                            "Ah ok, ik will die ticket van maandag." => "request",
                        _ => "other"
                    }));
                }

                Assert.Contains("Dagticket:", context);
                return Respond(new TextContent(last.Text switch
                {
                    "Bevestig aankoop" or "Ik bevestig" or "I confirm" or "Ik wil het kopen" or "Koop het" or "Koop dit dagticket." or
                        "Ja hoor, doe maar." or @"Yes\" or "Ik bevestig voor 21 december 2026." => "confirm",
                    "Nee bedankt, laat maar." or "Cancel the purchase. Do not buy the ticket." => "decline",
                    "Misschien, ik weet het nog niet." => "unclear",
                    "De ticket die ik net wou kopen. Is dat een dagticket?" => "day_ticket_question",
                    var text when text == purchaseDateChange => "change_date",
                    var text when text == purchaseDestinationChange => "change_destination",
                    var text when text == purchaseOriginChange => "change_origin",
                    _ => "other"
                }));
            }

            SawPurchaseResult |= messages.Any(message => message.Text.Contains("ticket-1") || message.Text.Contains("private-ticket-result"));
            SawTicketDetails |= messages.Any(message =>
                message.Text.Contains("019b3f2a-1111-7000-8000-000000000099") ||
                message.Contents.OfType<FunctionResultContent>().Any(result =>
                    result.Result?.ToString()?.Contains("019b3f2a-1111-7000-8000-000000000099") == true));
            var input = messages.Last(message => message.Role == ChatRole.User).Text;
            if (purchaseStationClarification &&
                (input.StartsWith(IndirectAmbiguousPurchase.TrimEnd('.'), StringComparison.Ordinal) || input == PurchaseDateCorrection))
                return Respond(new TextContent(StationClarification));
            if (purchaseStationClarification && input == UnrelatedTimetable)
                return last.Role == ChatRole.User ? Search("browse", date: "2026-12-23") : Respond(new TextContent(""));
            if (input == ClarifiedDeparture ||
                purchaseStationClarification && input.StartsWith(ChosenStation, StringComparison.Ordinal))
            {
                if (last.Role == ChatRole.User)
                {
                    if (input == ClarifiedDeparture)
                    {
                        Assert.Contains(messages, message => message.Role == ChatRole.User && message.Text == AmbiguousTimePurchase);
                        return Search("clarified", filtered: true);
                    }
                    return Search("clarified", to: ChosenStation, date: "2026-12-28", from: amendedOrigin);
                }
                if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "clarified" } clarified)
                {
                    using var results = JsonDocument.Parse(clarified.Result!.ToString()!);
                    if (results.RootElement.GetProperty("journeys").GetArrayLength() == 0)
                        return Respond(new TextContent("Geen resultaten."));
                    return Respond(new FunctionCallContent("offer", "buyTicket", new Dictionary<string, object?>
                    {
                        ["searchId"] = results.RootElement.GetProperty("searchId").GetString(),
                        ["proposeIfNeeded"] = true
                    }));
                }
                return Respond(new TextContent(""));
            }
            if (input == ExactStationDetailsQuestion + " Mijn tickets")
            {
                if (last.Role == ChatRole.User)
                    return Respond(new FunctionCallContent("details", "showStation",
                        new Dictionary<string, object?> { ["query"] = "Antwerpen-Luchtbal" }));
                if (last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "details"))
                    return Respond(new FunctionCallContent("list", "listTickets", new Dictionary<string, object?>()));
            }
            if (input.StartsWith("Change ticket ", StringComparison.Ordinal))
            {
                if (last.Role == ChatRole.User)
                    return Respond(new FunctionCallContent("reference", "changeListedTicket", new Dictionary<string, object?>
                    {
                        ["number"] = int.Parse(input.Split(' ')[2]),
                        ["newDate"] = input.Contains("2026-12-28") ? "2026-12-28" : null
                    }));
                if (last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "reference"))
                    return Respond(new TextContent("De wijziging wordt getoond."));
            }
            if (input == "Hello")
            {
                const string dutchInstruction = "Antwoord altijd in het Nederlands, ook als de gebruiker een andere taal gebruikt.";
                Assert.True(options?.Instructions?.Contains(dutchInstruction, StringComparison.Ordinal) == true ||
                    messages.Any(message => message.Role == ChatRole.System && message.Text.Contains(dutchInstruction, StringComparison.Ordinal)));
                return Respond(new TextContent(greeting));
            }
            if (input is StationDetailsQuestion or ExactStationDetailsQuestion)
                return last.Role == ChatRole.User
                    ? Respond(new FunctionCallContent("details", "showStation",
                        new Dictionary<string, object?> { ["query"] = input == StationDetailsQuestion ? "Antwerpen" : "Antwerpen-Luchtbal" }))
                    : Respond(new TextContent("Kies een station."));
            if (changeTicket && input == "Change my ticket")
            {
                if (last.Role == ChatRole.User)
                    return Respond(new FunctionCallContent("change", "startTicketChange", new Dictionary<string, object?>
                    {
                        ["from"] = "Lommel",
                        ["to"] = "Mol",
                        ["newDate"] = "2026-12-28"
                    }));
                if (last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "change"))
                {
                    if (failChangeTurn)
                        throw new InvalidOperationException("Scripted model failure");
                    return Respond(new TextContent("De opties worden getoond."));
                }
            }
            var stationPurchase = input.StartsWith("Koop een dagticket van Brussel naar Mol", StringComparison.Ordinal);
            if (stationPurchase || input.StartsWith(StationQuestion, StringComparison.Ordinal))
            {
                if (input.Contains("Gekozen station voor Brussel: Brussel-Noord."))
                {
                    if (last.Role == ChatRole.User)
                        return Respond(new FunctionCallContent("clarified", "findJourneys",
                            new Dictionary<string, object?> { ["from"] = clarifiedFrom, ["to"] = "Mol", ["date"] = searchDate }));
                    if (stationPurchase && last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "clarified" } clarified)
                    {
                        using var clarifiedSearch = JsonDocument.Parse(clarified.Result!.ToString()!);
                        return Respond(Buy("clarified-buy", clarifiedSearch.RootElement.GetProperty("searchId").GetString()));
                    }
                    return Respond(new TextContent(""));
                }

                if (last.Role == ChatRole.User)
                    return Respond(new FunctionCallContent("station", "searchStations",
                        new Dictionary<string, object?> { ["query"] = "Brussel", ["offerChoice"] = numberedStationClarification }));
                if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault(result => result.CallId == "station") is { } station)
                {
                    Assert.Contains("Brussel-Centraal", station.Result!.ToString());
                    Assert.Contains("Brussel-Noord", station.Result.ToString());
                    return input == StationQuestion || stationPurchase
                        ? Respond(new TextContent(StationClarification))
                        : Respond(new FunctionCallContent("station-list", "listTickets", new Dictionary<string, object?>()));
                }
                if (last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "station-list"))
                    return Respond(new TextContent(StationClarification));
            }
            if (listTickets && last.Role == ChatRole.User &&
                (input.StartsWith("Mijn tickets", StringComparison.Ordinal) || input is "Show tickets" or "Toon mijn treinkaartjes"))
                return Respond(new FunctionCallContent("list", "listTickets", new Dictionary<string, object?>()));
            if (listTickets && last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "list"))
                return Respond(new TextContent(input.StartsWith(DeparturesAndTickets, StringComparison.Ordinal)
                    ? blankTicketJourneyReply ? "" : DepartureAnswer : "De tickets worden getoond."));
            var destinationChange = input == purchaseDestinationChange || input == "Mol." && purchaseDestinationChange is not null;
            var originChange = input == purchaseOriginChange || input == "Mol." && purchaseOriginChange is not null;
            var revisedDestination = destinationChange ? amendedDestination : null;
            var revisedOrigin = originChange ? amendedOrigin : null;
            var buying = input.StartsWith("Koop", StringComparison.Ordinal) ||
                         input.StartsWith("Buy", StringComparison.Ordinal) || input == IndirectPurchase ||
                          input == purchaseDateChange || destinationChange || originChange ||
                         purchaseDateChange == UnspecifiedPurchaseDateChange && input == PurchaseDateCorrection;
            if (last.Role == ChatRole.User && input.Contains("ticket-1"))
                return Respond(new TextContent("Dagticket ticket-1 gekocht."));
            if (strayBuy)
            {
                if (last.Role == ChatRole.User)
                    return Search("stray-search", filtered: input.Contains("08:00"));
                if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "stray-search" } straySearch)
                {
                    using var results = JsonDocument.Parse(straySearch.Result!.ToString()!);
                    _searchId = results.RootElement.GetProperty("searchId").GetString();
                    var buy = Buy("stray", _searchId);
                    return input == PurchaseWithSelection ? Respond(buy, ShowCall("show")) : Respond(buy);
                }
                return Respond(new TextContent("Dagticket ticket-1 gekocht."));
            }
            if (firstSearchFilter is not null)
            {
                if (last.Role == ChatRole.User && buying)
                    return Search("window", filter: firstSearchFilter);
                if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "window" } windowResult)
                {
                    if (buyFromFirstSearchAfterRetry)
                    {
                        using var results = JsonDocument.Parse(windowResult.Result!.ToString()!);
                        _searchId = results.RootElement.GetProperty("searchId").GetString();
                    }
                    return Search("retry", filter: retrySearchFilter);
                }
                if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "retry" } retried)
                {
                    if (buyFromFirstSearchAfterRetry)
                        return Respond(Buy("retry-buy", _searchId));
                    using var results = JsonDocument.Parse(retried.Result!.ToString()!);
                    return Respond(Buy("retry-buy", results.RootElement.GetProperty("searchId").GetString()));
                }
            }
            if (last.Role == ChatRole.User && input is FilteredBrowse or PickSecond)
                return Search("search", filtered: messages.Any(message => message.Role == ChatRole.User && message.Text == FilteredBrowse));
            if (listTickets && input.StartsWith(PurchaseAndTickets, StringComparison.Ordinal) &&
                last.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == "first-buy"))
                return Respond(new FunctionCallContent("list", "listTickets", new Dictionary<string, object?>()));
            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "first-buy" })
                return Search("mixed", to: revisedDestination,
                    mixedCase: true, filtered: buying && input.Contains("08:00"),
                    departAfter: secondPurchaseDepartAfter, from: revisedOrigin);
            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "earlier-buy" or "late-buy" or "retry-buy" or "second-buy" })
                return Respond(new TextContent("Dagticket ticket-1 gekocht."));
            if (last.Role == ChatRole.User && (input.StartsWith("Toon") || input.StartsWith("Waar stopt") ||
                input == "Lijst van reizen" || buying))
            {
                var callId = refreshSelection && !buying && _refreshSearches++ >= departureCardsBeforeSelection
                    ? "refresh"
                    : "search";
                return Search(callId, to: revisedDestination, filtered: buying && input.Contains("08:00"), from: revisedOrigin);
            }
            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "search" or "earlier" or "mixed" or "late" or "refresh" } result)
            {
                SearchResult = result.Result!.ToString()!;
                if (result.CallId == "late")
                    return Respond(Buy("late-buy", _searchId));
                if (searchTwice)
                    return Search("search-again", "Brugge");
                if (refreshSelection && result.CallId == "search" && !input.StartsWith(DeparturesAndTickets, StringComparison.Ordinal))
                    return Respond(new TextContent(DepartureAnswer));
                if (listTickets && input.StartsWith(DeparturesAndTickets, StringComparison.Ordinal))
                    return Respond(new FunctionCallContent("list", "listTickets", new Dictionary<string, object?>()));
                if (!selectJourney)
                    return Respond(new TextContent(DepartureAnswer));

                using var results = JsonDocument.Parse(SearchResult);
                if (input is "Lijst van reizen" or FilteredBrowse)
                    return Respond(new TextContent("Er zijn twee reizen."));
                _searchId = results.RootElement.TryGetProperty("searchId", out var searchId) ? searchId.GetString() : null;
                if (buying)
                {
                    if (_searchId is null || results.RootElement.GetProperty("journeys").GetArrayLength() == 0)
                        return result.CallId == "earlier"
                            ? Respond(new TextContent("Geen reizen na die tijd. Wil je vroeger vertrekken?"))
                            : Search("earlier", mixedCase: true);
                    if (result.CallId == "mixed")
                        return Respond(Buy(secondPurchaseDepartAfter is null ? "duplicate" : "second-buy", _searchId));
                    if (unrelatedEmptySearch && result.CallId == "search")
                        return Search("late", departAfter: "23:00");
                    return result.CallId == "earlier"
                        ? Respond(Buy("earlier-buy", _searchId))
                        : Respond(Buy("first-buy", _searchId));
                }
                if (input.Contains("koop niets"))
                    return Respond(Buy("stray", _searchId), ShowCall("show"));
                var number = input.StartsWith("Toon reis ", StringComparison.Ordinal) &&
                    int.TryParse(input["Toon reis ".Length..], out var displayedNumber)
                    ? displayedNumber : input.Contains("eerste reis", StringComparison.Ordinal) ? 1 : 2;
                var fromEarlierCard = result.CallId == "refresh" && input != FreshDepartureRequest;
                return Show("show", number, fromEarlierCard);
            }
            if (buying)
                return Respond(new TextContent("Geen reizen na die tijd. Wil je vroeger vertrekken?"));

            if (last.Role == ChatRole.User && last.Text == "Hergebruik")
                return Show("reuse");

            var shown = last.Contents.OfType<FunctionResultContent>()
                .FirstOrDefault(content => content.CallId is "show" or "reuse" or "search-again" or "show-invalid");
            if (shown?.CallId == "search-again")
                return Respond(new TextContent(DepartureAnswer));
            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("De bot toont") == true)
            {
                if (listTickets && input.StartsWith(JourneyAndTickets, StringComparison.Ordinal))
                    return Respond(new FunctionCallContent("list", "listTickets", new Dictionary<string, object?>()));
                if (invalidShowAfterValid)
                    return Respond(new FunctionCallContent("show-invalid", "showJourney",
                        new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = 0 }));
                return Respond(new TextContent(input == CombinedRequest
                    ? DepartureAnswer
                    : cardOnlyReply));
            }

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("Geen vertrektijden passen", StringComparison.OrdinalIgnoreCase) == true)
                return Respond(new TextContent(""));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("no longer available") == true)
                return Respond(new TextContent(cardOnlyReply));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("Vraag welke kaart de reiziger bedoelt") == true)
                return Respond(new TextContent(Clarification));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("vertrekkaart is verlopen") == true)
                return Respond(new TextContent(CardExpired));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("kon niet worden geverifieerd") == true)
                return Respond(new TextContent(SelectionUnverified));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("geldig reisnummer") == true)
                return Respond(new TextContent("Kies een geldig reisnummer van de eerdere kaart."));

            if (shown?.CallId == "show-invalid")
                return Respond(new TextContent(cardOnlyReply));

            return Respond(new TextContent(shown?.CallId == "reuse"
                ? ModelCard
                : shown?.Result?.ToString()?.Contains("geen geldige stationsgegevens") == true
                    ? "Ik kan het traject niet tonen."
                    : greeting));
        }

        private Task<ChatResponse> Search(string callId, string? to = null, bool filtered = false, bool mixedCase = false,
            string? departAfter = null, (string Name, string Value)? filter = null, string? date = null, string? from = null)
        {
            var lowercase = callId == "refresh" && lowercaseRefresh;
            var target = to ?? searchTo;
            var arguments = new Dictionary<string, object?>
            {
                ["from"] = from ?? (mixedCase ? "LOMMEL" : lowercase ? "lommel" : "Lommel"),
                ["to"] = mixedCase ? MixedCase(target) : lowercase ? target.ToLowerInvariant() : target
            };
            if (!(callId == "search" && firstDateOmitted))
                arguments["date"] = date ?? searchDate;
            if (filtered)
                arguments["departAfter"] = "08:00";
            if (exactDeparture)
                arguments["departBefore"] = "08:00";
            if (departAfter is not null)
                arguments["departAfter"] = departAfter;
            if (departAfterFilter is not null)
                arguments["departAfter"] = departAfterFilter;
            if (departBeforeFilter is not null)
                arguments["departBefore"] = departBeforeFilter;
            if (arriveAfterFilter is not null)
                arguments["arriveAfter"] = arriveAfterFilter;
            if (arriveBeforeFilter is not null)
                arguments["arriveBefore"] = arriveBeforeFilter;
            if (filter is { } extra)
                arguments[extra.Name] = extra.Value;
            if (asCard is not null)
                arguments["asCard"] = asCard;
            if (callId == "search" && firstDepartAfter is not null)
                arguments["departAfter"] = firstDepartAfter;
            if (callId == "refresh" && refreshDepartAfter is not null)
                arguments["departAfter"] = refreshDepartAfter;
            if (callId == "search" && firstLimit is not null)
                arguments["limit"] = firstLimit;
            if (callId == "refresh" && refreshLimit is not null)
                arguments["limit"] = refreshLimit;
            return Respond(new FunctionCallContent(callId, "findJourneys", arguments));
        }

        private static string MixedCase(string value) =>
            string.Concat(value.Select((c, index) => index % 2 == 0 ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));

        private Task<ChatResponse> Show(string callId, int number = 2, bool fromEarlierCard = false) =>
            Respond(ShowCall(callId, number, fromEarlierCard));

        private FunctionCallContent ShowCall(string callId, int number = 2, bool fromEarlierCard = false)
        {
            var arguments = new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = number };
            if (fromEarlierCard)
                arguments["fromEarlierCard"] = true;
            if (DeparturesCardReference is { } reference)
                arguments["departuresCardReference"] = reference;
            return new FunctionCallContent(callId, "showJourney", arguments);
        }

        private FunctionCallContent Buy(string callId, string? searchId) => new(
            callId, "buyTicket", new Dictionary<string, object?>
            {
                ["searchId"] = searchId,
                ["proposeIfNeeded"] = proposeIfNeeded
            });

        private static Task<ChatResponse> Respond(params AIContent[] contents) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, contents)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
