using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using TicketServiceBot.API.Controllers;
using TicketServiceBot.Core;

namespace TicketServiceBot.Tests;

public class ChatCardContractTests
{
    private const string SelectionUnconfirmed = "Ik kon de gekozen reis niet bevestigen op basis van de bijgewerkte vertrektijden.";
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

    private const string TruncatedJourneys = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T12:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string RecurringJourneys = """
        {"total":2,"journeys":[
          {"date":"2026-12-21","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T00:30:00","arrival":"2026-12-21T04:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-20","boardingStopSequence":1,"alightingStopSequence":3}]},
          {"date":"2026-12-22","changes":0,"legs":[
            {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-22T00:30:00","arrival":"2026-12-22T04:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":3}]}
        ]}
        """;

    private const string ModelCard = "  {\"type\":\"AdaptiveCard\",\"version\":\"1.0\",\"body\":[]}";
    private const string CombinedRequest = "Toon de tweede reis en geef ook de eerste vertrektijd.";
    private const string DepartureAnswer = "De eerste trein vertrekt om 08:00.";
    private const string CardRequest = "Toon de gegevens nog eens maar dan in adaptive cards.";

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

    [Fact]
    public async Task OrdinaryJourneySearch_ReturnsDeparturesCardWithoutAskingForOne()
    {
        using var model = new ScriptedModel(selectJourney: false);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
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
        await using var app = await StartAsync(model, original, refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reply = await PostAsync(client, CardRequest);
        Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
        var lines = ReadCardLines(reply);
        var shown = lines.Skip(1).TakeWhile((line, index) => line.StartsWith($"{index + 1}. ")).ToArray();
        Assert.InRange(shown.Length, 2, 19);
        Assert.Contains($"{total - shown.Length} departures omitted. Narrow the search to see other departures.", lines);

        for (var number = 1; number <= shown.Length; number++)
        {
            Assert.Contains($"21/12 {start.AddMinutes(number - 1):HH:mm}", shown[number - 1]);
            Assert.Contains($"Trein {number}", ReadCardLines(await PostAsync(client, $"Toon reis {number}")));
        }

        Assert.Equal("Kies een geldig reisnummer van de eerdere kaart.",
            await PostAsync(client, $"Toon reis {shown.Length + 1}"));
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
    public async Task OneSuccessfulSearchAndOneEmptySearch_ShowTheSuccessfulDeparturesCard()
    {
        using var model = new ScriptedModel(selectJourney: false, searchTwice: true);
        await using var app = await StartAsync(model, Journeys, """{"total":0,"journeys":[]}""");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(new[]
        {
            "Vertrektijden",
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            "Kies een reisnummer om het traject te zien.",
            DepartureAnswer
        }, ReadCardLines(await PostAsync(client, CardRequest)));
    }

    [Theory]
    [InlineData("Toon in gewone tekst zonder adaptive cards.", false)]
    [InlineData("Toon de gegevens niet in adaptive cards.", false)]
    [InlineData(CardRequest, true)]
    public async Task ExplicitTextRequestOrAmbiguousResults_KeepText(string message, bool searchTwice)
    {
        using var model = new ScriptedModel(selectJourney: false, searchTwice: searchTwice);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, message));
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
            "TextBlock" => [item.GetProperty("text").GetString()!],
            _ => []
        });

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
    [InlineData(null, null, null, false, "Oostende")]
    [InlineData(5, null, null, false, "Oostende")]
    [InlineData(null, "08:00", "08:00:00", false, "Oostende")]
    [InlineData(null, "08:00", "08:00", true, "Oostende")]
    [InlineData(null, null, null, false, "oostende")]
    public async Task RefreshingShownDepartures_KeepsNumbersTiedToTheShownCard(
        int? refreshLimit, string? firstDepartAfter, string? refreshDepartAfter, bool firstDateOmitted,
        string refreshTo)
    {
        using var model = new ScriptedModel(refreshSelection: true, refreshLimit: refreshLimit,
            firstDepartAfter: firstDepartAfter, refreshDepartAfter: refreshDepartAfter,
            firstDateOmitted: firstDateOmitted, refreshTo: refreshTo);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(shown));

        var reply = await PostAsync(client, CardRequest);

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

    [Fact]
    public async Task RefreshingLoopingTrip_SelectsTheDisplayedBoardingStop()
    {
        const string journeys = """
            {"total":2,"journeys":[
              {"date":"2026-12-21","changes":0,"legs":[
                {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T10:00:00","stationNames":["Lommel","Brecht","Lommel","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":1,"alightingStopSequence":4}]},
              {"date":"2026-12-21","changes":0,"legs":[
                {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T09:00:00","arrival":"2026-12-21T10:00:00","stationNames":["Lommel","Oostende"],"isBus":false,"gtfsTripId":"T1","serviceDate":"2026-12-21","boardingStopSequence":3,"alightingStopSequence":4}]}
            ]}
            """;
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 10:00 · Overstappen: 0",
            ReadCardLines(await PostAsync(client, CardRequest)));

        using var card = JsonDocument.Parse(await PostAsync(client, "Toon reis 2"));
        var firstRow = card.RootElement.GetProperty("body").EnumerateArray()
            .First(item => item.GetProperty("type").GetString() == "ColumnSet");
        Assert.Equal("21/12 09:00", firstRow.GetProperty("columns")[0].GetProperty("items")[0]
            .GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(21, true)]
    public async Task RefreshingAcrossMidnight_ReplaysTheOriginalBounds(int startDay, bool hasDepartureCutoff)
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, startDay, 23, 59, 59, TimeSpan.FromHours(1)));
        var queries = new List<string>();
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys, clock,
            uri => queries.Add(Uri.UnescapeDataString(uri.Query)));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(await PostAsync(client, CardRequest)));
        clock.Now = clock.Now.AddSeconds(1);

        Assert.Contains("Trein 2", ReadCardLines(await PostAsync(client, "Toon reis 2")));
        Assert.Equal(2, queries.Count);
        Assert.Equal(hasDepartureCutoff, queries[0].Contains("&departBefore=23:59:59"));
        Assert.Equal(queries[0], queries[1]);
    }

    [Fact]
    public async Task SelectingAnEarlierCardNumberAfterChangingFilters_AsksForClarification()
    {
        using var model = new ScriptedModel(refreshSelection: true,
            firstDepartAfter: "08:00", refreshDepartAfter: "08:01");
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(await PostAsync(client, CardRequest)));
        Assert.Equal("Welke reis bedoel je?", await PostAsync(client, CardRequest));
    }

    [Fact]
    public async Task SelectingAnOlderCardWithTheSameFilters_AsksForDepartureTime()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(await PostAsync(client, "Lijst van reizen")));
        Assert.Contains("2. Lommel → Oostende · 21/12 10:00 → 21/12 14:00 · Overstappen: 0",
            ReadCardLines(await PostAsync(client, "Lijst van reizen")));

        Assert.Equal("Hoe laat vertrok de reis die je bedoelt?",
            await PostAsync(client, "Toon de tweede reis van de eerste kaart."));
    }

    [Fact]
    public async Task FreshSearchWithTheSameFilters_HonorsTheRequestedLimit()
    {
        using var model = new ScriptedModel(refreshSelection: true, selectJourney: false,
            fromEarlierCard: false, refreshLimit: 1);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Vertrektijden", ReadCardLines(await PostAsync(client, "Lijst van reizen"))[0]);
        var route = ReadCardLines(await PostAsync(client, "Toon alleen de eerste vertrekkende trein."));

        Assert.Equal("Lommel → Oostende", route[0]);
        Assert.Contains("Trein 1", route);
    }

    [Fact]
    public async Task FreshSelectionWithTheSameFilters_UsesTheCurrentNumbering()
    {
        using var model = new ScriptedModel(refreshSelection: true, fromEarlierCard: false);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        Assert.Contains("Trein 1", ReadCardLines(await PostAsync(client, CardRequest)));
    }

    [Fact]
    public async Task RefreshingWithSmallerLimit_StillSelectsDisplayedJourney()
    {
        using var model = new ScriptedModel(refreshSelection: true, refreshLimit: 1);
        await using var app = await StartAsync(model, Journeys, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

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
            hasDepartureToday ? departure : empty, hasDepartureToday ? empty : departure);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var card = JsonDocument.Parse(await PostAsync(client, "Toon de volgende trein in een adaptive card."));
        var firstRow = card.RootElement.GetProperty("body").EnumerateArray()
            .First(item => item.GetProperty("type").GetString() == "ColumnSet");
        Assert.Equal($"{cardDate} 11:00", firstRow.GetProperty("columns")[0].GetProperty("items")[0]
            .GetProperty("text").GetString());
        Assert.Equal("Trein 1", firstRow.GetProperty("columns")[1].GetProperty("items")[1]
            .GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TruncatedRefresh_RetriesToFindTheSelectedJourney(bool retryFindsJourney)
    {
        using var model = new ScriptedModel(refreshSelection: true, refreshLimit: 2);
        var refreshed = JsonNode.Parse(UpdatedJourneysWithoutSecond)!.AsObject();
        refreshed["total"] = 3;
        if (retryFindsJourney)
            refreshed["journeys"]!.AsArray().Add(JsonNode.Parse(Journeys)!["journeys"]![1]!.DeepClone());
        var queries = new List<string>();
        await using var app = await StartAsync(model, Journeys, refreshed.ToJsonString(),
            inspectJourneyRequest: uri => queries.Add(uri.Query));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, "Toon reis 2");

        if (retryFindsJourney)
            Assert.Contains("Trein 2", ReadCardLines(reply));
        else
            Assert.Contains("Ik kon de gekozen reis niet verifiëren op basis van de bijgewerkte resultaten.", reply);
        Assert.Equal(3, queries.Count);
        Assert.Contains("&limit=2", queries[1]);
        Assert.Contains("&limit=3", queries[2]);
    }

    [Fact]
    public async Task EmptyRefresh_ReportsNoMatchingDepartures()
    {
        using var model = new ScriptedModel(refreshSelection: true, cardOnlyReply: "Een overstap betekent dat je van trein verandert.");
        await using var app = await StartAsync(model, Journeys, """{"total":0,"journeys":[]}""");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, "Toon de tweede reis en wat betekent een overstap?");
        Assert.Contains("Ik kon de gekozen reis niet bevestigen omdat de bijgewerkte zoekopdracht geen passende vertrektijden opleverde.", reply);
        Assert.Contains("Een overstap betekent dat je van trein verandert.", reply);
    }

    [Theory]
    [InlineData(TruncatedJourneys)]
    [InlineData("""
        {"total":1,"journeys":[{"date":"2026-12-21","changes":0,"legs":[
          {"from":"Lommel","to":"Oostende","trainNumber":"1","departure":"2026-12-21T08:00:00","arrival":"2026-12-21T12:00:00","stationNames":["Lommel","Brecht","Oostende"],"isBus":false}
        ]}]}
        """)]
    public async Task IncompleteRefresh_MissingJourneyIsNotReportedAsGone(string refreshed)
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Contains("Ik kon de gekozen reis niet verifiëren op basis van de bijgewerkte resultaten.", reply);
    }

    [Theory]
    [InlineData(false, "22/12 00:30", "22/12 00:30", "22/12 04:00")]
    [InlineData(true, "21/12 01:30", "21/12 01:30", "21/12 04:00")]
    [InlineData(true, "21/12 01:30", "21/12 01:45", "21/12 04:00")]
    public async Task RefreshingSameTrainNumber_SelectsTheDisplayedTrip(
        bool sameDay, string shownDeparture, string selectedDeparture, string arrival)
    {
        using var model = new ScriptedModel(refreshSelection: true);
        var journeys = sameDay
            ? RecurringJourneys.Replace("2026-12-22T00:30", "2026-12-21T01:30")
                .Replace("2026-12-22", "2026-12-21")
                .Replace("\"T1\",\"serviceDate\":\"2026-12-21\"", "\"T2\",\"serviceDate\":\"2026-12-20\"")
            : RecurringJourneys;
        var refreshed = selectedDeparture == shownDeparture ? journeys : journeys.Replace("T01:30", "T01:45");
        await using var app = await StartAsync(model, journeys, refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains($"2. Lommel → Oostende · {shownDeparture} → {arrival} · Overstappen: 0", ReadCardLines(shown));

        var reply = await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende in gewone tekst.");

        Assert.Equal(string.Join("\n", new[]
        {
            "Lommel → Oostende",
            $"Trein 1 · {selectedDeparture} → {arrival}",
            "Lommel",
            "Brecht",
            "Oostende"
        }), reply);

        using var card = JsonDocument.Parse(await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
        var firstRow = card.RootElement.GetProperty("body").EnumerateArray()
            .First(item => item.GetProperty("type").GetString() == "ColumnSet");
        Assert.Equal(selectedDeparture, firstRow.GetProperty("columns")[0].GetProperty("items")[0]
            .GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("08:00", "08:00:00", false)]
    [InlineData("08:00", "08:00", true)]
    public async Task RefreshingWhenTheShownDepartureIsMissing_ShowsUpdatedDeparturesAndAsksAgain(
        string? firstDepartAfter, string? refreshDepartAfter, bool firstDateOmitted)
    {
        using var model = new ScriptedModel(refreshSelection: true,
            firstDepartAfter: firstDepartAfter, refreshDepartAfter: refreshDepartAfter,
            firstDateOmitted: firstDateOmitted);
        await using var app = await StartAsync(model, Journeys, UpdatedJourneysWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Vertrektijden",
            SelectionUnconfirmed,
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:30 → 21/12 13:30 · Overstappen: 0",
            "Kies een reisnummer om het traject te zien."
        }, ReadCardLines(reply));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RefreshWithOnlyDirectJourneys_DoesNotReportTheSelectedConnectionAsGone(
        bool textOnly, bool shortenCard)
    {
        using var model = new ScriptedModel(refreshSelection: true, cardOnlyReply: "");
        using var fixture = JsonDocument.Parse(Journeys);
        var connection = fixture.RootElement.GetProperty("journeys")[1].GetRawText();
        var earlierConnection = connection.Replace("T09:00:00", "T08:30:00").Replace("\"T2\"", "\"T5\"");
        var initial = $$"""{"total":2,"journeys":[{{earlierConnection}},{{connection}}]}""";
        var direct = fixture.RootElement.GetProperty("journeys")[0].GetRawText();
        var longDirect = direct.Replace("Lommel", new string('é', 7000)).Replace("\"T1\"", "\"T6\"");
        var refreshed = shortenCard
            ? $$"""{"total":2,"journeys":[{{direct}},{{longDirect}}]}"""
            : $$"""{"total":1,"journeys":[{{direct}}]}""";
        await using var app = await StartAsync(model, initial, refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = ReadCardLines(await PostAsync(client, CardRequest));
        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1", shown);

        var message = textOnly ? "Toon de tweede reis in gewone tekst." : "Toon reis 2";
        var reply = await PostAsync(client, message);
        var expected = new List<string>
        {
            "Vertrektijden",
            SelectionUnconfirmed,
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0"
        };
        if (shortenCard)
        {
            Assert.InRange(Encoding.Unicode.GetByteCount(reply), 1, 80 * 1024);
            expected.Add("1 departures omitted. Narrow the search to see other departures.");
        }
        expected.Add("Kies een reisnummer om het traject te zien.");
        Assert.Equal(expected, textOnly ? reply.Split('\n') : ReadCardLines(reply));
    }

    [Theory]
    [InlineData("Toon de tweede reis van Lommel naar Oostende in gewone tekst.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende in platte tekst.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende niet in adaptive cards.", "")]
    [InlineData("Toon de tweede reis van Lommel naar Oostende zonder kaart.", "")]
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

    [Fact]
    public async Task TextOnlyRequest_IgnoresModelCardFlag()
    {
        using var model = new ScriptedModel(selectJourney: false, asCard: true);
        await using var app = await StartAsync(model, Journeys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(DepartureAnswer, await PostAsync(client, "Toon de gegevens in gewone tekst."));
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
    public async Task MissingLegDetails_DoNotProduceAPartialCard(string property, string oldProperty)
    {
        using var model = new ScriptedModel();
        await using var app = await StartAsync(model, Journeys.Replace(property, oldProperty));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal("Ik kan het traject niet tonen.", await PostAsync(client, "Toon de tweede reis van Lommel naar Oostende."));
    }

    private static async Task<WebApplication> StartAsync(ScriptedModel model, string journeys, string? secondJourneys = null,
        TimeProvider? clock = null, Action<Uri>? inspectJourneyRequest = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddTicketServiceChatbot();
        builder.Services.AddSingleton(clock ?? new TestTimeProvider(DateTimeOffset.Parse("2026-12-21T10:00:00+01:00")));
        builder.Services.AddSingleton<IChatClient>(model);
        builder.Services.AddSingleton(new HttpClient(new TimetableBackend(journeys, secondJourneys, inspectJourneyRequest))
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

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TimetableBackend(string journeys, string? secondJourneys, Action<Uri>? inspectJourneyRequest) : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/journeys", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            inspectJourneyRequest?.Invoke(request.RequestUri);
            var body = _requests++ == 0 || secondJourneys is null ? journeys : secondJourneys;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(LimitJourneys(body, QueryLimit(request.RequestUri.Query)))
            });
        }

        private static string LimitJourneys(string body, int limit)
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject result && result["journeys"] is JsonArray journeys)
                {
                    while (journeys.Count > limit)
                        journeys.RemoveAt(journeys.Count - 1);
                    return result.ToJsonString();
                }
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException)
            {
                // Malformed fixtures pass through for the bot to reject.
            }

            return body;
        }

        private static int QueryLimit(string query)
        {
            foreach (var pair in query.TrimStart('?').Split('&'))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2 && parts[0] == "limit" && int.TryParse(parts[1], out var limit))
                    return limit;
            }

            return 10;
        }
    }

    private sealed class ScriptedModel(string greeting = "Hallo!", string cardOnlyReply = "",
        bool selectJourney = true, bool? asCard = null, bool searchTwice = false,
        bool invalidShowAfterValid = false, bool refreshSelection = false, int? refreshLimit = null,
        string? firstDepartAfter = null, string? refreshDepartAfter = null, bool firstDateOmitted = false,
        string refreshTo = "Oostende", bool fromEarlierCard = true, int? firstLimit = null) : IChatClient
    {
        private string? _searchId;
        private int _refreshSearches;

        public string? SearchResult { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var last = messages.Last();
            if (last.Role == ChatRole.User && (last.Text.StartsWith("Toon") || last.Text.StartsWith("Waar stopt") ||
                last.Text == "Lijst van reizen"))
            {
                var callId = refreshSelection && _refreshSearches++ > 0 ? "refresh" : "search";
                var departuresCardId = callId == "refresh" && fromEarlierCard && last.Text != "Lijst van reizen"
                    ? FirstCardSearchId(messages) : null;
                return Search(callId, callId == "refresh" ? refreshTo : "Oostende", departuresCardId);
            }

            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "search" or "refresh" } result)
            {
                SearchResult = result.Result!.ToString()!;
                if (SearchResult.Contains("ask for the departure time"))
                    return Respond(new TextContent("Hoe laat vertrok de reis die je bedoelt?"));
                if (SearchResult.Contains("ask for clarification"))
                    return Respond(new TextContent("Welke reis bedoel je?"));
                if (searchTwice)
                    return Search("search-again", "Brugge");
                if (refreshSelection && result.CallId == "search")
                    return Respond(new TextContent(DepartureAnswer));
                if (!selectJourney)
                    return Respond(new TextContent(DepartureAnswer));

                using var results = JsonDocument.Parse(SearchResult);
                var input = messages.Last(message => message.Role == ChatRole.User).Text;
                if (input == "Lijst van reizen")
                    return Respond(new TextContent("Er zijn twee reizen."));

                _searchId = results.RootElement.GetProperty("searchId").GetString();
                var number = input.StartsWith("Toon reis ") ? int.Parse(input["Toon reis ".Length..]) : 2;
                return Show("show", number, result.CallId == "refresh" && fromEarlierCard);
            }

            if (last.Role == ChatRole.User && last.Text == "Hergebruik")
                return Show("reuse");

            var shown = last.Contents.OfType<FunctionResultContent>().FirstOrDefault();
            if (shown?.CallId == "search-again")
                return Respond(new TextContent(DepartureAnswer));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.StartsWith("The bot will show the selected journey") == true)
            {
                if (invalidShowAfterValid)
                    return Respond(new FunctionCallContent("show-invalid", "showJourney",
                        new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = 0 }));
                return Respond(new TextContent(messages.Last(message => message.Role == ChatRole.User).Text == CombinedRequest
                    ? DepartureAnswer
                    : cardOnlyReply));
            }

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("could not be confirmed from the refreshed results") == true)
                return Respond(new TextContent(cardOnlyReply));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("No departures match this refreshed search") == true)
                return Respond(new TextContent(cardOnlyReply));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("could not be verified") == true)
                return Respond(new TextContent(cardOnlyReply));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("ask for clarification") == true)
                return Respond(new TextContent("Welke reis bedoel je?"));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("valid journey number from the earlier") == true)
                return Respond(new TextContent("Kies een geldig reisnummer van de eerdere kaart."));

            if (shown?.CallId == "show-invalid")
                return Respond(new TextContent(cardOnlyReply));

            return Respond(new TextContent(shown?.CallId == "reuse"
                ? ModelCard
                : shown?.Result?.ToString()?.Contains("no valid station details") == true
                    ? "Ik kan het traject niet tonen."
                    : greeting));
        }

        private static string? FirstCardSearchId(IEnumerable<ChatMessage> messages)
        {
            var result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>()
                .First(content => content.CallId == "search");
            using var search = JsonDocument.Parse(result.Result!.ToString()!);
            return search.RootElement.GetProperty("searchId").GetString();
        }

        private Task<ChatResponse> Search(string callId, string to, string? departuresCardId = null)
        {
            var arguments = new Dictionary<string, object?>
            {
                ["from"] = "Lommel",
                ["to"] = to
            };
            if (!(callId == "search" && firstDateOmitted))
                arguments["date"] = "2026-12-21";
            if (asCard is not null)
                arguments["asCard"] = asCard;
            if (callId == "search" && firstDepartAfter is not null)
                arguments["departAfter"] = firstDepartAfter;
            if (callId == "refresh" && refreshDepartAfter is not null)
                arguments["departAfter"] = refreshDepartAfter;
            if ((callId == "refresh" ? refreshLimit : firstLimit) is { } limit)
                arguments["limit"] = limit;
            if (departuresCardId is not null)
                arguments["departuresCardId"] = departuresCardId;
            return Respond(new FunctionCallContent(callId, "findJourneys", arguments));
        }

        private Task<ChatResponse> Show(string callId, int number = 2, bool fromEarlier = false)
        {
            var arguments = new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = number };
            if (fromEarlier)
                arguments["fromEarlierCard"] = true;
            return Respond(new FunctionCallContent(callId, "showJourney", arguments));
        }

        private static Task<ChatResponse> Respond(AIContent content) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
