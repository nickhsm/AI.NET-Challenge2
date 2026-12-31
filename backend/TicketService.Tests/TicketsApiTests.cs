using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TicketService.Contracts.Accounts;
using TicketService.Contracts.Tickets;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Seeder;

namespace TicketService.Tests;

public class TicketsApiTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static readonly DateOnly TravelDate = TimetableRepositoryTests.Monday;

    [Fact]
    public async Task Change_RejectsOldConfirmationAfterDateReturnsToOriginal()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var ticket = (await purchase.Content.ReadFromJsonAsync<TicketDto>())!;
        var oldConfirmation = new { originalDate = TravelDate, newDate = new DateOnly(2026, 12, 28), revision = ticket.Revision };
        using var first = await client.PatchAsJsonAsync($"/api/tickets/{ticket.Id}", oldConfirmation);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var updated = (await first.Content.ReadFromJsonAsync<TicketDto>())!;
        using var back = await client.PatchAsJsonAsync($"/api/tickets/{ticket.Id}", new
        {
            originalDate = updated.Date, newDate = TravelDate, revision = updated.Revision
        });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        using var replay = await client.PatchAsJsonAsync($"/api/tickets/{ticket.Id}", oldConfirmation);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        var current = Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!);
        Assert.Equal(TravelDate, current.Date);
        Assert.Equal(2, current.Revision);
    }

    [Fact]
    public async Task Change_UpdatesOnlyTheSelectedTicketsDate()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);

        using var change = await client.PatchAsJsonAsync($"/api/tickets/{original.Id}", new
        {
            revision = 0, originalDate = TravelDate, newDate = "2026-12-28", now = "2026-12-20T12:00:00+01:00"
        });

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        var updated = await change.Content.ReadFromJsonAsync<TicketDto>();
        Assert.Equal(original with { Date = new DateOnly(2026, 12, 28), Revision = 1 }, updated);
        var listed = await client.GetFromJsonAsync<TicketDto[]>("/api/tickets");
        Assert.Equal(updated, Assert.Single(listed!));
    }

    [Fact]
    public async Task Purchase_RetryAfterTicketDateChangeDoesNotCreateAnotherTicket()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        var request = new { from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid() };
        using var purchase = await client.PostAsJsonAsync("/api/tickets", request);
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);
        using var change = await client.PatchAsJsonAsync($"/api/tickets/{original.Id}", new
        {
            revision = 0, originalDate = TravelDate, newDate = "2026-12-28", now = "2026-12-20T12:00:00+01:00"
        });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        using var retry = await client.PostAsJsonAsync("/api/tickets", request);

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var ticket = await retry.Content.ReadFromJsonAsync<TicketDto>();
        Assert.Equal(original.Id, ticket!.Id);
        Assert.Equal(new DateOnly(2026, 12, 28), ticket.Date);
        Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!);
    }

    [Fact]
    public async Task Change_RejectsAnotherAccountsTicketWithoutChangingIt()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var owner = await LoginAsync(client, "owner@example.com");
        var other = await LoginAsync(client, "other@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", owner.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var ticket = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(ticket);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", other.ToString());
        using var change = await client.PatchAsJsonAsync($"/api/tickets/{ticket.Id}", new
        {
            revision = 0, originalDate = TravelDate, newDate = "2026-12-28", now = "2026-12-20T12:00:00+01:00"
        });
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", owner.ToString());
        Assert.Equal(ticket, Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!));
    }

    [Fact]
    public async Task Change_DoesNotTrustCallerSuppliedTime()
    {
        await SeedAsync();
        using var factory = CreateFactory(time: new FixedTimeProvider(DateTimeOffset.Parse("2026-12-22T12:00:00+01:00")));
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);
        using var change = await client.PatchAsJsonAsync($"/api/tickets/{original.Id}", new
        {
            revision = 0, originalDate = TravelDate, newDate = "2026-12-28", now = "2026-12-20T12:00:00+01:00"
        });
        Assert.False(change.IsSuccessStatusCode);
        Assert.Equal(original, Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!));
    }

    [Fact]
    public async Task Change_ConcurrentConfirmationsChangeTheTicketOnlyOnce()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);
        var request = new { revision = 0, originalDate = TravelDate, newDate = "2026-12-28", now = "2026-12-20T12:00:00+01:00" };

        var responses = await Task.WhenAll(
            client.PatchAsJsonAsync($"/api/tickets/{original.Id}", request),
            client.PatchAsJsonAsync($"/api/tickets/{original.Id}", request));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            var ticket = Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!);
            Assert.Equal(new DateOnly(2026, 12, 28), ticket.Date);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    [Theory]
    [InlineData("2026-12-22", "2026-12-20T12:00:00+01:00")]
    [InlineData("2026-12-20", "2026-12-20T12:00:00+01:00")]
    [InlineData("2026-12-19", "2026-12-20T12:00:00+01:00")]
    [InlineData("2026-12-28", "2026-12-22T12:00:00+01:00")]
    public async Task Change_RejectsUnavailableOrPastDatesAndLeavesTicketUnchanged(string newDate, string now)
    {
        await SeedAsync();
        using var factory = CreateFactory(time: new FixedTimeProvider(DateTimeOffset.Parse(now)));
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid()
        });
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);
        using var change = await client.PatchAsJsonAsync($"/api/tickets/{original.Id}", new
        {
            revision = 0, originalDate = TravelDate, newDate, now
        });

        Assert.False(change.IsSuccessStatusCode);
        Assert.Equal(original, Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!));
    }

    [Theory]
    [InlineData("2026-12-21T07:59:00+01:00", true)]
    [InlineData("2026-12-21T08:01:00+01:00", false)]
    public async Task Change_ToTodayRequiresAnUnpassedDeparture(string now, bool available)
    {
        await SeedAsync();
        using var factory = CreateFactory(time: new FixedTimeProvider(DateTimeOffset.Parse(now)));
        using var client = factory.CreateClient();
        var account = await LoginAsync(client, "traveller@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets", new
        {
            from = "Lommel", to = "Antwerpen-Centraal", date = "2026-12-28", operationId = Guid.NewGuid()
        });
        var original = await purchase.Content.ReadFromJsonAsync<TicketDto>();
        Assert.NotNull(original);

        using var change = await client.PatchAsJsonAsync($"/api/tickets/{original.Id}", new
        {
            revision = 0, originalDate = "2026-12-28", newDate = "2026-12-21"
        });
        Assert.Equal(available, change.IsSuccessStatusCode);
        var ticket = Assert.Single((await client.GetFromJsonAsync<TicketDto[]>("/api/tickets"))!);
        Assert.Equal(available ? TravelDate : new DateOnly(2026, 12, 28), ticket.Date);
    }

    [Fact]
    public async Task List_ReturnsOnlyTicketsOwnedByTheLoggedInAccount()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var first = await LoginAsync(client, "first@example.com");
        var second = await LoginAsync(client, "second@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.ToString());
        var empty = await client.GetFromJsonAsync<TicketDto[]>("/api/tickets");
        Assert.Empty(empty!);

        var request = new { from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid() };
        using var purchased = await client.PostAsJsonAsync("/api/tickets", request);
        Assert.Equal(HttpStatusCode.Created, purchased.StatusCode);
        var expected = await purchased.Content.ReadFromJsonAsync<TicketDto>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.ToString());
        using var other = await client.PostAsJsonAsync("/api/tickets", request);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.ToString());
        var listed = await client.GetFromJsonAsync<TicketDto[]>("/api/tickets");
        Assert.Equal(expected, Assert.Single(listed!));
    }

    [Theory]
    [InlineData(null, "account-required")]
    [InlineData("Bearer not-a-guid", "account-required")]
    [InlineData("Bearer 00000000-0000-0000-0000-000000000001", "unknown-account")]
    public async Task List_RejectsUnvalidatedAccounts(string? authorization, string title)
    {
        await database.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        if (authorization is not null) client.DefaultRequestHeaders.Add("Authorization", authorization);

        using var response = await client.GetAsync("/api/tickets");
        await AssertRejectedAsync(response, HttpStatusCode.Unauthorized, title);
    }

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

    [Theory]
    [InlineData("23:59:59", true)]
    [InlineData("24:00:00", false)]
    public async Task Purchase_RequiresTheFirstDepartureToBeOnTheTicketDate(string departure, bool available)
    {
        await database.ResetAsync();
        var db = database.Context;
        TimetableRepositoryTests.SeedNetwork(db);
        TimetableRepositoryTests.AddTrip(db, 100, "100", ("Lommel", departure), ("Antwerpen-Centraal", "24:30:00"));
        await db.SaveChangesAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var journeys = await client.GetFromJsonAsync<JsonElement>(
            $"/api/journeys?from=Lommel&to=Antwerpen-Centraal&date={TravelDate:yyyy-MM-dd}");
        Assert.Single(journeys.GetProperty("journeys").EnumerateArray());

        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());
        using var purchase = await client.PostAsJsonAsync("/api/tickets",
            new { from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId = Guid.NewGuid() });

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

        await using var db = database.NewContext();
        Assert.Equal(firstId, (await db.Tickets.SingleAsync()).Id);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherAccount.ToString());
        using var otherBuyer = await client.PostAsJsonAsync("/api/tickets", request);
        Assert.Equal(HttpStatusCode.Created, otherBuyer.StatusCode);
        var otherId = (await otherBuyer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(firstId, otherId);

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

    [Theory]
    [InlineData(false, "antwerpen-centraal", "07:59:59", false)]
    [InlineData(false, "mol", "8:00", false)]
    [InlineData(true, "antwerpen-centraal", "07:59:59", false)]
    [InlineData(true, "mol", "8:00", false)]
    [InlineData(true, "antwerpen-centraal", "8:00", true)]
    public async Task Purchase_ReplaysOnlyMatchingParameters(bool overlap, string retryTo, string retryDeparture, bool matches)
    {
        await SeedAsync();
        using var factory = CreateFactory(overlap ? new OverlapTicketInserts() : null);
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());
        var operationId = Guid.NewGuid();
        var request = new { from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId, departAfter = "08:00:00" };
        var retry = new { from = " lommel ", to = retryTo, date = TravelDate, operationId, departAfter = retryDeparture };
        var firstPost = client.PostAsJsonAsync("/api/tickets", request);
        if (!overlap)
            await firstPost;
        var retryPost = client.PostAsJsonAsync("/api/tickets", retry);
        using var first = await firstPost;
        using var second = await retryPost;

        await using var db = database.NewContext();
        var stored = await db.Tickets.SingleAsync();
        if (matches)
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            Assert.Equal(stored.Id, (await first.Content.ReadFromJsonAsync<TicketDto>())!.Id);
            Assert.Equal(stored.Id, (await second.Content.ReadFromJsonAsync<TicketDto>())!.Id);
        }
        else
        {
            var winner = first.StatusCode == HttpStatusCode.Created ? first : second;
            var loser = winner == first ? second : first;
            Assert.Equal(HttpStatusCode.Created, winner.StatusCode);
            Assert.Equal(stored.Id, (await winner.Content.ReadFromJsonAsync<TicketDto>())!.Id);
            Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            var problem = await loser.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("operation-id-conflict", problem.GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task Purchase_DoesNotReplayATicketWithUnknownOriginalBounds()
    {
        await SeedAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var buyer = await LoginAsync(client, "buyer@example.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", buyer.ToString());
        var operationId = Guid.NewGuid();
        await using var db = database.NewContext();
        db.Tickets.Add(new Ticket
        {
            Id = Guid.NewGuid(),
            AccountId = buyer,
            OperationId = operationId,
            From = "Lommel",
            To = "Antwerpen-Centraal",
            Date = TravelDate
        });
        await db.SaveChangesAsync();

        using var response = await client.PostAsJsonAsync("/api/tickets",
            new { from = "Lommel", to = "Antwerpen-Centraal", date = TravelDate, operationId });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await db.Tickets.CountAsync());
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

    private WebApplicationFactory<Program> CreateFactory(SaveChangesInterceptor? interceptor = null, TimeProvider? time = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", database.Context.Database.GetConnectionString());
            builder.ConfigureTestServices(services =>
                services.AddSingleton<TimeProvider>(time ?? new FixedTimeProvider(DateTimeOffset.Parse("2026-12-20T12:00:00+01:00"))));
            if (interceptor is not null)
                builder.ConfigureTestServices(services =>
                    services.AddDbContext<TicketServiceDbContext>(options => options.AddInterceptors(interceptor)));
        });

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private sealed class OverlapTicketInserts : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _ready;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Ticket>().Any(entry => entry.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _ready) == 2)
                    _bothReady.SetResult();
                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return result;
        }
    }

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
