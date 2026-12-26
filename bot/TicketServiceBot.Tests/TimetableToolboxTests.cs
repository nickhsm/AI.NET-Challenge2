using System.Net;
using System.Text.Json;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Tests;

public class TimetableToolboxTests
{
    [Theory]
    [InlineData("2026-12-14T08:00:00Z", "2026-12-14", "09:00:00", "2026-12-21")] // Monday counts into next week
    [InlineData("2026-12-16T08:00:59Z", "2026-12-16", "09:00:59", "2026-12-21")]
    [InlineData("2026-12-20T08:00:00Z", "2026-12-20", "09:00:00", "2026-12-21")]
    [InlineData("2026-12-14T23:30:00Z", "2026-12-15", "00:30:00", "2026-12-21")] // Brussels is an hour ahead of UTC
    public void CurrentDateTime_ReturnsTodayTheTimeAndTheNextMonday(string utc, string today, string time, string nextMonday)
    {
        var toolbox = Toolbox(new StubHandler(_ => Ok("{}")), DateTimeOffset.Parse(utc));

        var answer = toolbox.CurrentDateTime();

        Assert.StartsWith(today, answer);
        Assert.Contains($"het is nu {time}.", answer);
        Assert.Contains($"Volgende maandag: {nextMonday}", answer);
    }

    [Fact]
    public async Task FindJourneys_SendsEveryFilter()
    {
        var handler = new StubHandler(_ => Ok("""{"total":0,"journeys":[]}"""));

        var body = await Toolbox(handler).FindJourneys(
            "Lommel", "Antwerpen-Centraal", "2026-12-21",
            departAfter: "14:00", departBefore: "18:00", arriveAfter: "15:00", arriveBefore: "20:00", limit: 500);

        Assert.Equal("""{"total":0,"journeys":[]}""", body);
        Assert.Equal(
            "/api/journeys?from=Lommel&to=Antwerpen-Centraal&date=2026-12-21&limit=500&departAfter=14:00&departBefore=18:00&arriveAfter=15:00&arriveBefore=20:00",
            Uri.UnescapeDataString(handler.LastRequest!.PathAndQuery));
    }

    [Fact]
    public async Task FindJourneys_WithoutDateOrTimeChecksTomorrowWhenTodayHasNoDepartures()
    {
        var queries = new List<string>();
        const string tomorrow = """{"total":1,"journeys":[{"date":"2026-12-15"}]}""";
        var handler = new StubHandler(request =>
        {
            queries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            return Ok(queries.Count == 1 ? """{"total":0,"journeys":[]}""" : tomorrow);
        });

        var result = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Equal(tomorrow, result);
        Assert.Collection(queries,
            today => Assert.EndsWith("&date=2026-12-14&limit=1&departAfter=09:00:00&departBefore=23:59:59", today),
            nextDay => Assert.EndsWith("&date=2026-12-15&limit=1&departAfter=00:00&departBefore=23:59:59", nextDay));
    }

    [Fact]
    public async Task FindJourneys_WithoutDateOrTimeReturnsTomorrowsEarlierConnectingJourney()
    {
        const string connecting = """{"total":1,"journeys":[{"date":"2026-12-15","legs":[{"departure":"2026-12-15T00:30:00"}]}]}""";
        // Like the repository: without departAfter it stops at the first direct journey at 06:00.
        const string direct = """{"total":1,"journeys":[{"date":"2026-12-15","legs":[{"departure":"2026-12-15T06:00:00"}]}]}""";
        var handler = new StubHandler(request =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            if (query.Contains("date=2026-12-14")) return Ok("""{"total":0,"journeys":[]}""");
            return Ok(query.Contains("departAfter=00:00") ? connecting : direct);
        });

        var result = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Equal(connecting, result);
    }

    [Theory]
    [InlineData("2026-12-20T23:30:00Z", "00:30:00")]
    [InlineData("2026-12-21T17:02:59+08:00", "10:02:59")]
    public async Task FindJourneys_WithoutDateOrTimeReturnsTodaysDepartureWithoutCheckingTomorrow(string now, string expectedTime)
    {
        var requests = 0;
        const string departure = """{"total":8,"journeys":[{"date":"2026-12-21"}]}""";
        var handler = new StubHandler(request =>
        {
            requests++;
            Assert.EndsWith($"&date=2026-12-21&limit=1&departAfter={expectedTime}&departBefore=23:59:59",
                Uri.UnescapeDataString(request.RequestUri!.Query));
            return Ok(departure);
        });

        var result = await Toolbox(handler, DateTimeOffset.Parse(now).ToUniversalTime())
            .FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Equal(departure, result);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task FindJourneys_KeepsATodaysOnlySearchWithinToday()
    {
        var queries = new List<string>();
        var handler = new StubHandler(request =>
        {
            queries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            return Ok("""{"total":0,"journeys":[]}""");
        });
        var toolbox = Toolbox(handler);

        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-14", departAfter: "13:04:59");
        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-14", departAfter: "23:00");
        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", departAfter: "23:00");
        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-15", departAfter: "08:00");

        Assert.Collection(queries,
            earliest => Assert.EndsWith("&date=2026-12-14&limit=10&departAfter=13:04:59&departBefore=23:59:59", earliest),
            today => Assert.EndsWith("&date=2026-12-14&limit=10&departAfter=23:00&departBefore=23:59:59", today),
            defaulted => Assert.EndsWith("&date=2026-12-14&limit=10&departAfter=23:00&departBefore=23:59:59", defaulted),
            future => Assert.EndsWith("&date=2026-12-15&limit=10&departAfter=08:00", future));
    }

    [Fact]
    public async Task FindJourneys_KeepsAnExplicitAfterMidnightSearchOpen()
    {
        var handler = new StubHandler(_ => Ok("""{"total":0,"journeys":[]}"""));

        await Toolbox(handler).FindJourneys(
            "Lommel", "Antwerpen-Centraal", "2026-12-14", departAfter: "24:30");

        Assert.EndsWith("&date=2026-12-14&limit=10&departAfter=24:30",
            Uri.UnescapeDataString(handler.LastRequest!.PathAndQuery));
    }

    [Fact]
    public async Task FindJourneys_KeepsExplicitAfterMidnightArrivalSearchesOpen()
    {
        var queries = new List<string>();
        var handler = new StubHandler(request =>
        {
            queries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            return Ok("""{"total":0,"journeys":[]}""");
        });
        var toolbox = Toolbox(handler);

        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-14", arriveAfter: "24:30");
        await toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-14", arriveBefore: "24:45");

        Assert.Collection(queries,
            after => Assert.EndsWith("&date=2026-12-14&limit=10&arriveAfter=24:30", after),
            before => Assert.EndsWith("&date=2026-12-14&limit=10&arriveBefore=24:45", before));
    }

    [Fact]
    public async Task FindJourneys_WithoutDateOrTimeDoesNotRetryAnUnknownTimetable()
    {
        var requests = 0;
        var handler = new StubHandler(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent("""{"title":"outside-coverage"}""")
            };
        });

        var result = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Contains("outside-coverage", result);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task FindJourneys_WithoutDateOrTimeChecksTomorrowWhenCoverageStartsTomorrow()
    {
        var queries = new List<string>();
        const string departure = """{"total":1,"journeys":[{"date":"2026-12-15"}]}""";
        var handler = new StubHandler(request =>
        {
            queries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            return queries.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent("""{"title":"outside-coverage","firstDate":"2026-12-15","lastDate":"2026-12-31"}""")
                }
                : Ok(departure);
        });

        var result = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Contains("outside-coverage", result);
        Assert.Contains(departure, result);
        Assert.Collection(queries,
            today => Assert.EndsWith("&date=2026-12-14&limit=1&departAfter=09:00:00&departBefore=23:59:59", today),
            nextDay => Assert.EndsWith("&date=2026-12-15&limit=1&departAfter=00:00&departBefore=23:59:59", nextDay));
    }

    [Fact]
    public async Task FindJourneys_WithoutDateOrTimeDoesNotRetryAGenericHttpFailure()
    {
        var requests = 0;
        var handler = new StubHandler(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"title":"boom"}""")
            };
        });

        var result = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen-Centraal");

        Assert.Contains("HTTP 500", result);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task SearchStations_EscapesTheQuery()
    {
        var handler = new StubHandler(_ => Ok("[]"));

        await Toolbox(handler).SearchStations("Gent Sint");

        Assert.Equal("/api/stations?query=Gent%20Sint", handler.LastRequest!.PathAndQuery);
    }

    [Fact]
    public async Task FindJourneys_HandsTheErrorBodyToTheAgent()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = new StringContent("""{"title":"unknown-station"}""")
        });

        var body = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen", "2026-12-21");

        Assert.StartsWith("HTTP 422:", body);
        Assert.Contains("unknown-station", body);
    }

    [Fact]
    public async Task FindJourneys_SurvivesAnUnreachableBackend()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));

        var body = await Toolbox(handler).FindJourneys("Lommel", "Antwerpen", "2026-12-21");

        Assert.Contains("unreachable", body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_AfterFailedWindowAndBroaderSearch_BlocksInEitherCompletionOrder(bool broadCompletesFirst)
    {
        var handler = new GatedJourneyHandler(holdNarrow: broadCompletesFirst);
        var toolbox = Toolbox(handler);

        var result = await toolbox.RunJourneyTurnAsync(async () =>
        {
            var narrow = toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-21", departAfter: "23:00");
            var broad = toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-21", departAfter: "08:00");
            if (!broadCompletesFirst)
                handler.ReleaseNarrow();
            var broadBody = await broad;
            handler.ReleaseNarrow();
            await narrow;
            using var document = JsonDocument.Parse(broadBody);
            return toolbox.RequestTicketPurchase(document.RootElement.GetProperty("searchId").GetString()!);
        }, cardRequested: false, textOnly: false, purchaseAllowed: true, state: new TimetableSessionState());

        Assert.Null(result.Purchase);
        Assert.StartsWith("Geen reizen na die tijd.", result.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_AfterBroaderSearchStartedFirst_BlocksWhenRequestedWindowFails(bool broadCompletesFirst)
    {
        var handler = new GatedJourneyHandler(holdNarrow: broadCompletesFirst, holdBroad: !broadCompletesFirst);
        var toolbox = Toolbox(handler);

        var result = await toolbox.RunJourneyTurnAsync(async () =>
        {
            var broad = toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-21", departAfter: "08:00");
            var narrow = toolbox.FindJourneys("Lommel", "Antwerpen-Centraal", "2026-12-21", departAfter: "23:00");
            if (!broadCompletesFirst)
                handler.ReleaseBroad();
            var broadBody = await broad;
            handler.ReleaseNarrow();
            await narrow;
            using var document = JsonDocument.Parse(broadBody);
            return toolbox.RequestTicketPurchase(document.RootElement.GetProperty("searchId").GetString()!);
        }, cardRequested: false, textOnly: false, purchaseAllowed: true, state: new TimetableSessionState());

        Assert.Null(result.Purchase);
        Assert.StartsWith("Geen reizen na die tijd.", result.Text);
    }

    private static TimetableToolbox Toolbox(HttpMessageHandler handler, DateTimeOffset? now = null) => new(
        new HttpClient(handler) { BaseAddress = new Uri("http://timetable") },
        new FixedTimeProvider(now ?? DateTimeOffset.Parse("2026-12-14T08:00:00Z")));

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class GatedJourneyHandler(bool holdNarrow, bool holdBroad = false) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _narrowGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _broadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseNarrow() => _narrowGate.TrySetResult();
        public void ReleaseBroad() => _broadGate.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var narrow = Uri.UnescapeDataString(request.RequestUri!.Query).Contains("departAfter=23:00");
            if (narrow && holdNarrow)
                await _narrowGate.Task;
            if (!narrow && holdBroad)
                await _broadGate.Task;
            return narrow ? Ok("""{"total":0,"journeys":[]}""") : Ok("""{"total":1,"journeys":[{}]}""");
        }
    }
}
