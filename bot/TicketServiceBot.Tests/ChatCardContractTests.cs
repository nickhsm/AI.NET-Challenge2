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
            "Lommel → Mol → Antwerpen-Centraal",
            "Overstap: Antwerpen-Centraal",
            "Vervangbus · 21/12 10:10 → 21/12 13:00",
            "Antwerpen-Centraal → Brugge → Oostende"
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
        Assert.Contains("Lommel → Mol → Antwerpen-Centraal", lines);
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

    private static async Task<WebApplication> StartAsync(ScriptedModel model, string journeys)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddTicketServiceChatbot();
        builder.Services.AddSingleton<IChatClient>(model);
        builder.Services.AddSingleton(new HttpClient(new TimetableBackend(journeys))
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

    private sealed class TimetableBackend(string journeys) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/journeys", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(journeys) });
        }
    }

    private sealed class ScriptedModel(string greeting = "Hallo!", string cardOnlyReply = "") : IChatClient
    {
        private string? _searchId;

        public string? SearchResult { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var last = messages.Last();
            if (last.Role == ChatRole.User && (last.Text.StartsWith("Toon") || last.Text == "Lijst van reizen"))
                return Respond(new FunctionCallContent("search", "findJourneys", new Dictionary<string, object?>
                {
                    ["from"] = "Lommel", ["to"] = "Oostende", ["date"] = "2026-12-21"
                }));

            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "search" } result)
            {
                SearchResult = result.Result!.ToString()!;
                using var results = JsonDocument.Parse(SearchResult);
                if (messages.Last(message => message.Role == ChatRole.User).Text == "Lijst van reizen")
                    return Respond(new TextContent("Er zijn twee reizen."));

                _searchId = results.RootElement.GetProperty("searchId").GetString();
                return Show("show");
            }

            if (last.Role == ChatRole.User && last.Text == "Hergebruik")
                return Show("reuse");

            var shown = last.Contents.OfType<FunctionResultContent>().FirstOrDefault();
            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("will show") == true)
                return Respond(new TextContent(messages.Last(message => message.Role == ChatRole.User).Text == CombinedRequest
                    ? DepartureAnswer
                    : cardOnlyReply));

            return Respond(new TextContent(shown?.CallId == "reuse"
                ? ModelCard
                : shown?.Result?.ToString()?.Contains("no valid station details") == true
                    ? "Ik kan het traject niet tonen."
                    : greeting));
        }

        private Task<ChatResponse> Show(string callId) => Respond(new FunctionCallContent(
            callId, "showJourney", new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = 2 }));

        private static Task<ChatResponse> Respond(AIContent content) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
