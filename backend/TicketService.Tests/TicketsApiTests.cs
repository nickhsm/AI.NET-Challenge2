using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Contracts.Accounts;
using TicketService.Infrastructure.Seeder;

namespace TicketService.Tests;

public class TicketsApiTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static readonly DateOnly TravelDate = TimetableRepositoryTests.Monday;

    [Fact]
    public async Task Purchase_IssuesADayTicketForACompleteJourneyWithAChange()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        var otherAccount = await LoginAsync(client, "other@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        var operationId = Guid.NewGuid();
        using var response = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "lommel",
            to = "antwerpen-centraal",
            date = TravelDate,
            accountId = otherAccount,
            operationId
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var ticket = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = ticket.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("Lommel", ticket.GetProperty("from").GetString());
        Assert.Equal("Antwerpen-Centraal", ticket.GetProperty("to").GetString());
        Assert.Equal("2026-12-21", ticket.GetProperty("date").GetString());

        // There is no ticket read API yet. Verify the persisted owner and survival of timetable replacement.
        await using var db = database.NewContext();
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await GtfsSeeder.TruncateTimetableAsync(connection, transaction, CancellationToken.None);
            await transaction.CommitAsync();
        }
        Assert.Empty(await db.Stations.ToListAsync());
        var storedTicket = await db.Tickets.SingleAsync();
        Assert.Equal(id, storedTicket.Id);
        Assert.Equal(buyer, storedTicket.AccountId);
        Assert.Equal(operationId, storedTicket.OperationId);
        Assert.Equal("Lommel", storedTicket.From);
        Assert.Equal("Antwerpen-Centraal", storedTicket.To);
        Assert.Equal(TravelDate, storedTicket.Date);
    }

    [Theory]
    [InlineData(null, "account-required")]
    [InlineData("Bearer not-a-guid", "account-required")]
    [InlineData("Bearer 00000000-0000-0000-0000-000000000001", "unknown-account")]
    public async Task Purchase_RejectsUnvalidatedAccounts(string? authorization, string title)
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        if (authorization is not null)
            client.DefaultRequestHeaders.Add("Authorization", authorization);

        using var response = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            operationId = Guid.NewGuid()
        });

        await AssertRejectedAsync(response, HttpStatusCode.Unauthorized, title);
    }

    [Theory]
    [InlineData("Antwerpen-Centraal", "2026-12-20", HttpStatusCode.UnprocessableEntity, "outside-coverage")]
    [InlineData("Antwerpen-Centraal", "2026-12-22", HttpStatusCode.UnprocessableEntity, "no-journey")]
    [InlineData("Antwerpen-Centraal", "2026-12-21", HttpStatusCode.UnprocessableEntity, "no-journey")]
    [InlineData("Lommel", "2026-12-21", HttpStatusCode.UnprocessableEntity, "no-journey")]
    [InlineData("Antwerpen", "2026-12-21", HttpStatusCode.UnprocessableEntity, "unknown-station")]
    [InlineData(" ", "2026-12-21", HttpStatusCode.BadRequest, "invalid-ticket")]
    [InlineData("Antwerpen-Centraal", null, HttpStatusCode.BadRequest, "invalid-ticket")]
    public async Task Purchase_RejectsInvalidOrUnavailableJourneys(string to, string? date, HttpStatusCode status, string title)
    {
        await SeedAsync(connectionDeparture: "09:04"); // Mol requires a five-minute change.
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var response = await client.PostAsJsonAsync("/api/tickets", new { from = "Lommel", to, date, operationId = Guid.NewGuid() });

        await AssertRejectedAsync(response, status, title);
    }

    [Fact]
    public async Task Purchase_DistinguishesAnEmptyTimetableFromNoJourney()
    {
        await database.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var response = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            operationId = Guid.NewGuid()
        });

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "timetable-empty");
    }

    [Fact]
    public async Task Purchase_RechecksTheRequestedDepartureTimeInTheTransaction()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var tooLate = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            departAfter = "08:30",
            operationId = Guid.NewGuid()
        });
        await AssertRejectedAsync(tooLate, HttpStatusCode.UnprocessableEntity, "no-journey");

        using var onTime = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            departAfter = "08:00",
            departBefore = "08:01",
            operationId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, onTime.StatusCode);
    }

    [Fact]
    public async Task Purchase_AcceptsAnExactDepartureTimeAgainstTheRealTimetable()
    {
        await database.ResetAsync();
        var db = database.Context;
        TimetableRepositoryTests.SeedNetwork(db);
        TimetableRepositoryTests.AddTrip(db, 100, "100", ("Lommel", "07:59:59"), ("Antwerpen-Centraal", "09:00:00"));
        TimetableRepositoryTests.AddTrip(db, 110, "110", ("Lommel", "08:00:00"), ("Antwerpen-Centraal", "09:00:00"));
        TimetableRepositoryTests.AddTrip(db, 120, "120", ("Lommel", "08:00:01"), ("Antwerpen-Centraal", "09:00:00"));
        await db.SaveChangesAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var journeys = await client.GetAsync(
            $"/api/journeys?from=Lommel&to=Antwerpen-Centraal&date={TravelDate:yyyy-MM-dd}&departAfter=08:00&departBefore=08:00");
        Assert.Equal(HttpStatusCode.OK, journeys.StatusCode);
        var result = await journeys.Content.ReadFromJsonAsync<JsonElement>();
        var journey = Assert.Single(result.GetProperty("journeys").EnumerateArray());
        Assert.Equal("110", journey.GetProperty("legs")[0].GetProperty("trainNumber").GetString());

        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            departAfter = "08:00",
            departBefore = "08:00",
            operationId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, purchase.StatusCode);
    }

    [Theory]
    [InlineData("07:59:59", true)]
    [InlineData("08:00:00", false)]
    public async Task SearchAndPurchase_UseAnExclusiveDepartureCutoff(string departure, bool available)
    {
        await database.ResetAsync();
        var db = database.Context;
        TimetableRepositoryTests.SeedNetwork(db);
        TimetableRepositoryTests.AddTrip(db, 100, "100", ("Lommel", departure), ("Antwerpen-Centraal", "09:00:00"));
        await db.SaveChangesAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var journeys = await client.GetFromJsonAsync<JsonElement>(
            $"/api/journeys?from=Lommel&to=Antwerpen-Centraal&date={TravelDate:yyyy-MM-dd}&departBefore=08:00");
        Assert.Equal(available ? 1 : 0, journeys.GetProperty("journeys").GetArrayLength());

        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            departBefore = "08:00",
            operationId = Guid.NewGuid()
        });
        if (available)
            Assert.Equal(HttpStatusCode.Created, purchase.StatusCode);
        else
            await AssertRejectedAsync(purchase, HttpStatusCode.UnprocessableEntity, "no-journey");
    }

    [Fact]
    public async Task Purchase_AcceptsTheRequestedDepartureWindowAndRejectsMalformedTimes()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var invalid = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            departAfter = "25:61",
            operationId = Guid.NewGuid()
        });
        await AssertRejectedAsync(invalid, HttpStatusCode.BadRequest, "invalid-ticket");
    }

    [Fact]
    public async Task Purchase_RetryWithTheSameOperationIdReturnsTheExistingTicket()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        var otherAccount = await LoginAsync(client, "other@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());
        var operationId = Guid.NewGuid();
        var request = new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate,
            operationId
        };

        using var first = await client.PostAsJsonAsync("/api/tickets", request);
        using var retry = await client.PostAsJsonAsync("/api/tickets", request);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var retryId = (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(firstId, retryId);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherAccount.ToString());
        using var otherBuyer = await client.PostAsJsonAsync("/api/tickets", request);
        Assert.Equal(HttpStatusCode.Created, otherBuyer.StatusCode);
        var otherId = (await otherBuyer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(firstId, otherId);

        await using var db = database.NewContext();
        Assert.Equal(2, await db.Tickets.CountAsync());
    }

    [Fact]
    public async Task Purchase_RequiresAnOperationId()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());

        using var response = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel",
            to = "Antwerpen-Centraal",
            date = TravelDate
        });

        await AssertRejectedAsync(response, HttpStatusCode.BadRequest, "invalid-ticket");
    }

    private async Task AssertRejectedAsync(HttpResponseMessage response, HttpStatusCode status, string title)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(title, problem.GetProperty("title").GetString());
        if (title == "outside-coverage")
        {
            Assert.Equal("2026-12-21", problem.GetProperty("firstDate").GetString());
            Assert.Equal("2026-12-28", problem.GetProperty("lastDate").GetString());
        }
        await using var db = database.NewContext();
        Assert.False(await db.Tickets.AnyAsync());
    }

    private WebApplicationFactory<Program> CreateFactory() => new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.UseSetting("ConnectionStrings:Default", database.Context.Database.GetConnectionString()));

    private async Task SeedAsync(string connectionDeparture = "09:05")
    {
        await database.ResetAsync();
        var db = database.Context;
        TimetableRepositoryTests.SeedNetwork(db);
        TimetableRepositoryTests.AddTrip(db, 100, "100", ("Lommel", "08:00"), ("Mol", "09:00"));
        TimetableRepositoryTests.AddTrip(db, 200, "200", ("Mol", connectionDeparture), ("Antwerpen-Centraal", "10:00"));
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> LoginAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/accounts/login", new { email });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseDto>())!.AccountId;
    }
}
