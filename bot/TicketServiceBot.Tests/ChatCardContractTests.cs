using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using TicketServiceBot.API.Controllers;
using TicketServiceBot.Core;

namespace TicketServiceBot.Tests;

public class ChatCardContractTests
{
    private const string Journeys = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T12:00:00","stops":["Lommel","Brecht","Oostende"],"isBus":false}]},
          {"date":"2026-12-21","changes":1,"legs":[
            {"from":"Lommel","to":"Antwerpen-Centraal","trainNumber":"2","departure":"2026-12-21T09:00:00","arrival":"2026-12-21T10:00:00","stops":["Lommel","Mol","Antwerpen-Centraal"],"isBus":false},
            {"from":"Antwerpen-Centraal","to":"Oostende","trainNumber":"3","departure":"2026-12-21T10:10:00","arrival":"2026-12-21T13:00:00","stops":["Antwerpen-Centraal","Brugge","Oostende"],"isBus":true}]}
        ]}
        """;

    private const string ModelCard = "  {\"type\":\"AdaptiveCard\",\"version\":\"1.0\",\"body\":[]}";
    private const string CombinedRequest = "Toon de tweede reis en geef ook de eerste vertrektijd.";
    private const string DepartureAnswer = "De eerste trein vertrekt om 08:00.";
    private const string CardRequest = "Toon de gegevens nog eens maar dan in adaptive cards.";

    [Theory]
    [InlineData(CardRequest)]
    [InlineData("Waar stopt de trein?")]
    [InlineData("Toon waar de trein stopt.")]
    public async Task SingleJourney_ExplicitRequestShowsVerticalRouteWithoutShowJourney(string message)
    {
        using var model = new ScriptedModel(selectJourney: false);
        using var fixture = JsonDocument.Parse(Journeys);
        var single = $$"""{"total":1,"journeys":[{{fixture.RootElement.GetProperty("journeys")[0].GetRawText()}}]}""";
        await using var app = await StartAsync(model, single);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, "Lijst van reizen"));
        using var priorSearch = JsonDocument.Parse(model.SearchResult!);
        var reply = await PostAsync(client, message);
        using var freshSearch = JsonDocument.Parse(model.SearchResult!);
        Assert.NotEqual(priorSearch.RootElement.GetProperty("searchId").GetString(),
            freshSearch.RootElement.GetProperty("searchId").GetString());
        Assert.Equal(new[]
        {
            "Lommel → Oostende", "Trein 1 · 21/12 08:00 → 21/12 12:00", "Lommel", "Brecht", "Oostende", DepartureAnswer
        }, ReadCardLines(reply));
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

        Assert.Equal(new[]
        {
            "Vertrektijden",
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            "Kies een reisnummer om het traject te zien.",
            DepartureAnswer
        }, ReadCardLines(await PostAsync(client, message)));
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

    [Theory]
    [InlineData("Lijst van reizen", false)]
    [InlineData("Toon de gegevens niet in adaptive cards.", false)]
    [InlineData(CardRequest, true)]
    public async Task NoUnambiguousCardRequestOrResult_KeepsText(string message, bool searchTwice)
    {
        using var model = new ScriptedModel(selectJourney: false, searchTwice: searchTwice);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, message));
    }

    private static string[] ReadCardLines(string reply)
    {
        using var card = JsonDocument.Parse(reply);
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        return card.RootElement.GetProperty("body").EnumerateArray()
            .Select(block => block.GetProperty("text").GetString()!).ToArray();
    }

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
            leg => Assert.False(leg.TryGetProperty("stops", out _)));

        using var card = JsonDocument.Parse(reply);
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        Assert.Equal("1.0", card.RootElement.GetProperty("version").GetString());
        var lines = card.RootElement.GetProperty("body").EnumerateArray()
            .Select(block => block.GetProperty("text").GetString()).ToArray();
        Assert.Equal(new[]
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
        }, lines);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.Equal("Er zijn twee reizen.", await PostAsync(client, "Lijst van reizen"));
    }

    [Fact]
    public async Task SelectedJourney_PreservesTheDepartureAnswerInTheSameCard()
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var card = JsonDocument.Parse(await PostAsync(client, CombinedRequest));
        Assert.Equal("AdaptiveCard", card.RootElement.GetProperty("type").GetString());
        var lines = card.RootElement.GetProperty("body").EnumerateArray()
            .Select(block => block.GetProperty("text").GetString()).ToArray();
        Assert.Contains("Mol", lines);
        Assert.Single(lines, line => line == DepartureAnswer);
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
    [InlineData("stops", "oldStops")]
    [InlineData("isBus", "oldIsBus")]
    public async Task MissingLegDetails_DoNotProduceAPartialCard(string property, string oldProperty)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys.Replace(property, oldProperty));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Ik kan het traject niet tonen.", await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Purchase_IsPostedOnceWithBearerAfterExplicitRequestAndLogin(bool loggedIn)
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        if (loggedIn)
            Assert.Contains("ingelogd", await PostAsync(client, "$login user@example.com"));
        Assert.Equal("Er zijn twee reizen.", await PostAsync(client, "Lijst van reizen"));
        var card = await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende, maar koop niets.");
        Assert.Contains("AdaptiveCard", card);
        Assert.Empty(purchases);

        var reply = await PostAsync(client, "Koop een dagticket van Lommel naar Oostende op 21 december 2026 na 08:00.");
        if (!loggedIn)
        {
            Assert.Contains("e-mailadres", reply);
            Assert.Empty(purchases);
            reply = await PostAsync(client, "user@example.com");
        }

        Assert.Equal("Dagticket ticket-1 gekocht.", reply);
        Assert.Equal("Hallo!", await PostAsync(client, "Hallo"));
        Assert.Equal("""{"from":"Lommel","to":"Oostende","date":"2026-12-21"}""", Assert.Single(purchases));
    }

    [Fact]
    public async Task Purchase_WithNoMatchingDeparturesOffersAlternativesWithoutBuying()
    {
        using var model = new ScriptedModel();
        var purchases = new List<string>();
        await using var app = await StartAsync(model, Journeys, purchases, noLateDepartures: true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, "$login user@example.com");

        Assert.Equal("Geen reizen na die tijd. Wil je vroeger vertrekken?",
            await PostAsync(client, "Koop een dagticket na 08:00."));
        Assert.Empty(purchases);

        Assert.Equal("Dagticket ticket-1 gekocht.", await PostAsync(client, "Koop het dagticket voor vroeger."));
        Assert.Single(purchases);
    }

    private static async Task<WebApplication> StartAsync(ScriptedModel model, string journeys,
        List<string>? purchases = null, bool noLateDepartures = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddTicketServiceChatbot();
        builder.Services.AddSingleton<IChatClient>(model);
        builder.Services.AddSingleton(new HttpClient(new TimetableBackend(journeys, purchases, noLateDepartures))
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

    private sealed class TimetableBackend(string journeys, List<string>? purchases, bool noLateDepartures) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string accountId = "019b3f2a-1111-7000-8000-000000000001";
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/journeys":
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Null(request.Headers.Authorization);
                    var filtered = request.RequestUri.Query.Contains("departAfter");
                    if (filtered)
                        Assert.Contains("departAfter=08:00", Uri.UnescapeDataString(request.RequestUri.Query));
                    var body = filtered && noLateDepartures ? """{"total":0,"journeys":[]}""" : journeys;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
                case "/api/accounts/login" when purchases is not null:
                    return new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent($$"""{"accountId":"{{accountId}}"}""") };
                case "/api/tickets" when purchases is not null:
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("Bearer " + accountId, request.Headers.Authorization?.ToString());
                    purchases.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                    return new HttpResponseMessage(HttpStatusCode.Created)
                        { Content = new StringContent("""{"id":"ticket-1","from":"Lommel","to":"Oostende","date":"2026-12-21"}""") };
                default:
                    throw new InvalidOperationException("Unexpected backend request: " + request.RequestUri);
            }
        }
    }

    private sealed class ScriptedModel(string greeting = "Hallo!", string cardOnlyReply = "",
        bool selectJourney = true, bool? asCard = null, bool searchTwice = false) : IChatClient
    {
        private string? _searchId;

        public string? SearchResult { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var last = messages.Last();
            var input = messages.Last(message => message.Role == ChatRole.User).Text;
            if (last.Role == ChatRole.User && input.Contains("ticket-1"))
                return Respond(new TextContent("Dagticket ticket-1 gekocht."));
            if (last.Role == ChatRole.User && (input.StartsWith("Toon") || input.StartsWith("Waar stopt") ||
                input == "Lijst van reizen" || input.StartsWith("Koop")))
                return Search("search", filtered: input.StartsWith("Koop") && input.Contains("08:00"));
            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "search" or "earlier" } result)
            {
                SearchResult = result.Result!.ToString()!;
                if (searchTwice)
                    return Search("search-again", "Brugge");
                if (!selectJourney)
                    return Respond(new TextContent(DepartureAnswer));

                using var results = JsonDocument.Parse(SearchResult);
                if (input == "Lijst van reizen")
                    return Respond(new TextContent("Er zijn twee reizen."));
                if (!results.RootElement.TryGetProperty("searchId", out var searchId))
                    return Search("earlier");
                _searchId = searchId.GetString();
                if (input.StartsWith("Koop"))
                    return Respond(Buy("buy", _searchId), Buy("duplicate", _searchId));
                if (input.Contains("koop niets"))
                    return Respond(Buy("stray", _searchId), ShowCall("show"));
                return Show("show");
            }
            if (input.StartsWith("Koop"))
                return Respond(new TextContent("Geen reizen na die tijd. Wil je vroeger vertrekken?"));

            if (last.Role == ChatRole.User && last.Text == "Hergebruik")
                return Show("reuse");

            var shown = last.Contents.OfType<FunctionResultContent>()
                .FirstOrDefault(content => content.CallId is "show" or "reuse" or "search-again");
            if (shown?.CallId == "search-again")
                return Respond(new TextContent(DepartureAnswer));
            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("will show") == true)
                return Respond(new TextContent(input == CombinedRequest
                    ? DepartureAnswer
                    : cardOnlyReply));

            return Respond(new TextContent(shown?.CallId == "reuse"
                ? ModelCard
                : shown?.Result?.ToString()?.Contains("no valid station details") == true
                    ? "Ik kan het traject niet tonen."
                    : greeting));
        }

        private Task<ChatResponse> Search(string callId, string to = "Oostende", bool filtered = false)
        {
            var arguments = new Dictionary<string, object?>
            {
                ["from"] = "Lommel", ["to"] = to, ["date"] = "2026-12-21"
            };
            if (filtered)
                arguments["departAfter"] = "08:00";
            if (asCard is not null)
                arguments["asCard"] = asCard;
            return Respond(new FunctionCallContent(callId, "findJourneys", arguments));
        }

        private Task<ChatResponse> Show(string callId) => Respond(ShowCall(callId));

        private FunctionCallContent ShowCall(string callId) => new(
            callId, "showJourney", new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = 2 });

        private static FunctionCallContent Buy(string callId, string? searchId) => new(
            callId, "buyTicket", new Dictionary<string, object?> { ["searchId"] = searchId });

        private static Task<ChatResponse> Respond(params AIContent[] contents) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, contents)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
