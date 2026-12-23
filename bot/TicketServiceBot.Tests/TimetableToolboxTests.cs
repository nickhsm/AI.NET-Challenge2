using System.Net;
using System.Text.Json;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Tests;

public class TimetableToolboxTests
{
    [Theory]
    [InlineData("2026-12-14T08:00:00Z", "2026-12-14", "2026-12-21")] // Monday counts into next week
    [InlineData("2026-12-16T08:00:00Z", "2026-12-16", "2026-12-21")]
    [InlineData("2026-12-20T08:00:00Z", "2026-12-20", "2026-12-21")]
    [InlineData("2026-12-14T23:30:00Z", "2026-12-15", "2026-12-21")] // Brussels is an hour ahead of UTC
    public void CurrentDate_ReturnsTodayAndTheNextMonday(string utc, string today, string nextMonday)
    {
        var toolbox = Toolbox(new StubHandler(_ => Ok("{}")), DateTimeOffset.Parse(utc));

        var answer = toolbox.CurrentDate();

        Assert.StartsWith(today, answer);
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
        }, cardRequested: false, textOnly: false, purchaseAllowed: true);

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
        }, cardRequested: false, textOnly: false, purchaseAllowed: true);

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
