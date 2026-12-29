using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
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
    private const string DepartureAnswer = "De eerste trein vertrekt om 08:00.";
    private const string CardRequest = "Toon de gegevens nog eens maar dan in adaptive cards.";
    private const string FreshDepartureRequest = "Toon de eerste reis volgens de nieuwste dienstregeling.";
    private const string Clarification = "Welke vertrektijden bedoel je?";
    private const string CardExpired = "Deze kaart is verlopen. Zoek de vertrektijden opnieuw.";
    private const string SelectionUnverified = "Ik kan de gekozen reis niet verifiëren.";
    private const string NoDepartures = "De gekozen reis is niet meer beschikbaar en er zijn geen vertrektijden meer voor deze zoekopdracht.";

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

        var reply = await PostAsync(client, "Toon de volgende trein in een adaptive card.");

        Assert.Contains($"Trein 1 · {cardDate} 11:00 → {cardDate} 12:00", ReadCardLines(reply));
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
            leg => Assert.False(leg.TryGetProperty("stationNames", out _)));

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
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("2. Lommel → Oostende · 21/12 09:00 → 21/12 13:00 · Overstappen: 1",
            ReadCardLines(shown));

        var reply = await PostAsync(client, CardRequest);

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
        }, ReadCardLines(reply));
    }

    [Fact]
    public async Task FreshSearchAfterShowingDepartures_UsesTheNewOrder()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            ReadCardLines(await PostAsync(client, CardRequest)));

        var reply = await PostAsync(client, FreshDepartureRequest);

        Assert.Contains("Trein 2 · 21/12 09:00 → 21/12 10:00", ReadCardLines(reply));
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
        await using var app = await StartAsync(model, Journeys, refreshed);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var reference = CardReference(await PostAsync(client, CardRequest));
        model.DeparturesCardReference = reference;
        var reply = await PostAsync(client, "Toon de tweede reis van kaart 1.");

        if (retryStillTruncated)
        {
            Assert.Equal(SelectionUnverified, reply);
            Assert.Equal(SelectionUnverified, await PostAsync(client, "Toon de tweede reis van kaart 1."));
            using var search = JsonDocument.Parse(model.SearchResult!);
            Assert.Equal(reference, Assert.Single(search.RootElement.GetProperty("matchingDeparturesCardReferences")
                .EnumerateArray()).GetString());
        }
        else
        {
            Assert.Contains("Trein 2 · 21/12 09:00 → 21/12 10:00", ReadCardLines(reply));
        }
    }

    [Fact]
    public async Task SelectingAnEarlierDeparture_WhenTheRefreshIsEmpty_ConfirmsThatNoDeparturesRemain()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, """{"total":0,"journeys":[]}""");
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
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Contains("Vertrektijden", ReadCardLines(await PostAsync(client, CardRequest)));

        Assert.Equal(Clarification, await PostAsync(client, "Toon reis 2 van de vorige kaart."));
    }

    [Theory]
    [InlineData(1, "Trein 1 · 21/12 10:00 → 21/12 14:00")]
    [InlineData(2, "Trein 2 · 21/12 09:00 → 21/12 10:00")]
    [InlineData(3, null)]
    [InlineData(null, null)]
    public async Task SelectingAfterTwoCardsWithTheSameFilters_UsesTheReferencedCard(int? reference, string? expectedLeg)
    {
        using var model = new ScriptedModel(refreshSelection: true, departureCardsBeforeSelection: 2);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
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
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys.Replace("Brecht", "Geel"),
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
            Assert.Contains("Geel", ReadCardLines(reply));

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
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys, time: clock, requests: requests);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        model.DeparturesCardReference = CardReference(await PostAsync(client, CardRequest));
        clock.Now = clock.Now.AddSeconds(2);

        var reply = await PostAsync(client, "Toon de tweede reis van de vorige kaart.");

        Assert.Contains("Trein 2 · 21/12 09:00 → 21/12 10:00", ReadCardLines(reply));
        Assert.DoesNotContain("departBefore", requests[1]);
        Assert.Equal("24:00", QueryHelpers.ParseQuery(requests[2])["departBefore"].ToString());
    }

    [Fact]
    public async Task GoneDepartureNoticeIsIncludedInPlainText()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, UpdatedJourneysWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await PostAsync(client, CardRequest);

        var reply = await PostAsync(client, "Toon de tweede reis in gewone tekst.");

        Assert.Contains("De gekozen reis is niet meer beschikbaar.", reply);
        Assert.Contains("09:30", reply);
    }

    [Fact]
    public async Task SelectingAnotherDepartureFromTheShownCard_KeepsItsNumbering()
    {
        using var model = new ScriptedModel(refreshSelection: true);
        await using var app = await StartAsync(model, Journeys, RefreshedJourneys);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var shown = await PostAsync(client, CardRequest);
        Assert.Contains("1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            ReadCardLines(shown));

        var second = await PostAsync(client, CardRequest);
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
        }, ReadCardLines(second));

        var reply = await PostAsync(client, "Toon de eerste reis van Lommel naar Oostende.");

        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "Trein 1 · 21/12 10:00 → 21/12 14:00",
            "Lommel",
            "Brecht",
            "Oostende"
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
        await using var app = await StartAsync(model, Journeys, UpdatedJourneysWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Vertrektijden",
            ReadCardLines(reply)[1],
            "1. Lommel → Oostende · 21/12 08:00 → 21/12 12:00 · Overstappen: 0",
            "2. Lommel → Oostende · 21/12 09:30 → 21/12 13:30 · Overstappen: 0",
            "Kies een reisnummer om het traject te zien.",
            "De gekozen reis is niet meer beschikbaar. Kies opnieuw uit de bijgewerkte vertrektijden."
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

        Assert.Equal(new[]
        {
            "Lommel → Oostende",
            "Trein 410 · 23/12 01:00 → 23/12 05:00",
            "Lommel",
            "Brecht",
            "Oostende"
        }, ReadCardLines(reply));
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
        Assert.Equal(new[]
        {
            "Lommel → Oostende", "Trein 410 · 21/12 02:00 → 21/12 05:00", "Lommel", "Brecht", "Oostende"
        }, ReadCardLines(reply));
    }

    [Fact]
    public async Task SelectingGoneOccurrence_ShowsUpdatedDeparturesAndAsksAgain()
    {
        using var model = new ScriptedModel(refreshSelection: true, searchDate: "2026-12-22");
        await using var app = await StartAsync(model, ConsecutiveOccurrences, ConsecutiveOccurrencesWithoutSecond);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        await PostAsync(client, CardRequest);
        var reply = await PostAsync(client, CardRequest);

        Assert.Equal(new[]
        {
            "Vertrektijden",
            ReadCardLines(reply)[1],
            "1. Lommel → Oostende · 22/12 01:00 → 22/12 05:00 · Overstappen: 0",
            "Kies een reisnummer om het traject te zien.",
            "De gekozen reis is niet meer beschikbaar. Kies opnieuw uit de bijgewerkte vertrektijden."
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
            "Trein 2 · 21/12 09:00 → 21/12 10:00",
            "Lommel",
            "Mol",
            "Antwerpen-Centraal",
            "Overstap: Antwerpen-Centraal",
            "Vervangbus · 21/12 10:10 → 21/12 13:00",
            "Antwerpen-Centraal",
            "Brugge",
            "Oostende"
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

    private static string CardReference(string reply) => ReadCardLines(reply)[1]["Kaart ".Length..];

    private static async Task<WebApplication> StartAsync(ScriptedModel model, string journeys,
        string? refreshedJourneys = null, int refreshAfterRequests = 1, TimeProvider? time = null,
        List<string>? requests = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddTicketServiceChatbot();
        builder.Services.AddSingleton<TimeProvider>(time ?? new FixedTimeProvider(DateTimeOffset.Parse("2026-12-21T10:00:00+01:00")));
        builder.Services.AddSingleton<IChatClient>(model);
        builder.Services.AddSingleton(new HttpClient(new TimetableBackend(journeys, refreshedJourneys, refreshAfterRequests, requests))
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

    private sealed class TimetableBackend(string journeys, string? refreshedJourneys, int refreshAfterRequests,
        List<string>? requests) : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/journeys", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            requests?.Add(request.RequestUri.Query);
            var body = _requests++ < refreshAfterRequests || refreshedJourneys is null ? journeys : refreshedJourneys;
            var limit = int.Parse(QueryHelpers.ParseQuery(request.RequestUri.Query)["limit"].ToString());
            try
            {
                using var result = JsonDocument.Parse(body);
                var results = result.RootElement.GetProperty("journeys");
                if (results.GetArrayLength() > limit)
                    body = JsonSerializer.Serialize(new
                    {
                        total = result.RootElement.GetProperty("total").GetInt32(),
                        journeys = results.EnumerateArray().Take(limit)
                    });
            }
            catch (JsonException)
            {
                // Return malformed fixtures as-is so the bot handles them.
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class ScriptedModel(string greeting = "Hallo!", string cardOnlyReply = "",
        bool selectJourney = true, bool? asCard = null, bool searchTwice = false,
        bool invalidShowAfterValid = false, bool refreshSelection = false, int? refreshLimit = null,
        string? firstDepartAfter = null, string? refreshDepartAfter = null, bool firstDateOmitted = false,
        bool lowercaseRefresh = false, string searchDate = "2026-12-21",
        int departureCardsBeforeSelection = 1) : IChatClient
    {
        private string? _searchId;
        private int _refreshSearches;

        public string? SearchResult { get; private set; }
        public string? DeparturesCardReference { get; set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var last = messages.Last();
            if (last.Role == ChatRole.User && (last.Text.StartsWith("Toon") || last.Text.StartsWith("Waar stopt") ||
                last.Text == "Lijst van reizen"))
            {
                var callId = refreshSelection && _refreshSearches++ >= departureCardsBeforeSelection
                    ? "refresh"
                    : "search";
                return Search(callId, "Oostende");
            }

            if (last.Contents.OfType<FunctionResultContent>().FirstOrDefault() is { CallId: "search" or "refresh" } result)
            {
                SearchResult = result.Result!.ToString()!;
                if (searchTwice)
                    return Search("search-again", "Brugge");
                if (refreshSelection && result.CallId == "search")
                    return Respond(new TextContent(DepartureAnswer));
                if (!selectJourney)
                    return Respond(new TextContent(DepartureAnswer));

                using var results = JsonDocument.Parse(SearchResult);
                var request = messages.Last(message => message.Role == ChatRole.User).Text;
                if (request == "Lijst van reizen")
                    return Respond(new TextContent("Er zijn twee reizen."));

                _searchId = results.RootElement.TryGetProperty("searchId", out var searchId) ? searchId.GetString() : null;
                var number = request.Contains("eerste reis", StringComparison.Ordinal) ? 1 : 2;
                return Show("show", number, result.CallId == "refresh" && request != FreshDepartureRequest);
            }

            if (last.Role == ChatRole.User && last.Text == "Hergebruik")
                return Show("reuse");

            var shown = last.Contents.OfType<FunctionResultContent>().FirstOrDefault();
            if (shown?.CallId == "search-again")
                return Respond(new TextContent(DepartureAnswer));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("will show") == true)
            {
                if (invalidShowAfterValid)
                    return Respond(new FunctionCallContent("show-invalid", "showJourney",
                        new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = 0 }));
                return Respond(new TextContent(messages.Last(message => message.Role == ChatRole.User).Text == CombinedRequest
                    ? DepartureAnswer
                    : cardOnlyReply));
            }

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("no departures match") == true)
                return Respond(new TextContent(NoDepartures));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("no longer available") == true)
                return Respond(new TextContent(cardOnlyReply));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("ask for clarification") == true)
                return Respond(new TextContent(Clarification));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("card has expired") == true)
                return Respond(new TextContent(CardExpired));

            if (shown?.CallId == "show" && shown.Result?.ToString()?.Contains("could not be verified") == true)
                return Respond(new TextContent(SelectionUnverified));

            if (shown?.CallId == "show-invalid")
                return Respond(new TextContent(cardOnlyReply));

            return Respond(new TextContent(shown?.CallId == "reuse"
                ? ModelCard
                : shown?.Result?.ToString()?.Contains("no valid station details") == true
                    ? "Ik kan het traject niet tonen."
                    : greeting));
        }

        private Task<ChatResponse> Search(string callId, string to)
        {
            var lowercase = callId == "refresh" && lowercaseRefresh;
            var arguments = new Dictionary<string, object?>
            {
                ["from"] = lowercase ? "lommel" : "Lommel",
                ["to"] = lowercase ? to.ToLowerInvariant() : to
            };
            if (!(callId == "search" && firstDateOmitted))
                arguments["date"] = searchDate;
            if (asCard is not null)
                arguments["asCard"] = asCard;
            if (callId == "search" && firstDepartAfter is not null)
                arguments["departAfter"] = firstDepartAfter;
            if (callId == "refresh" && refreshDepartAfter is not null)
                arguments["departAfter"] = refreshDepartAfter;
            if (callId == "refresh" && refreshLimit is not null)
                arguments["limit"] = refreshLimit;
            return Respond(new FunctionCallContent(callId, "findJourneys", arguments));
        }

        private Task<ChatResponse> Show(string callId, int number = 2, bool fromEarlierCard = false)
        {
            var arguments = new Dictionary<string, object?> { ["searchId"] = _searchId, ["number"] = number };
            if (fromEarlierCard)
                arguments["fromEarlierCard"] = true;
            if (DeparturesCardReference is { } reference)
                arguments["departuresCardReference"] = reference;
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
