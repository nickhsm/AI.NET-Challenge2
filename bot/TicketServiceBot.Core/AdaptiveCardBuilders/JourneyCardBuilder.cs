using System.Globalization;
using System.Text.Json;

namespace TicketServiceBot.Core.AdaptiveCardBuilders;

internal static class JourneyCardBuilder
{
    public static string Build(JourneyDetails journey, string companionText) =>
        Serialize(Route(journey), companionText);

    public static string BuildDepartures(JourneyDetails[] journeys, string companionText, string reference) =>
        Serialize(Departures(journeys, reference), companionText);

    private static string Serialize(List<object> body, string companionText)
    {
        if (!string.IsNullOrWhiteSpace(companionText))
            body.Add(new { type = "TextBlock", text = companionText, wrap = true, separator = true });

        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.0",
            ["body"] = body
        });
    }

    public static string PlainText(JourneyDetails journey, string companionText)
    {
        var first = journey.Legs[0];
        var last = journey.Legs[^1];
        var lines = new List<string> { $"{first.From} → {last.To}" };

        for (var index = 0; index < journey.Legs.Length; index++)
        {
            var leg = journey.Legs[index];
            if (index > 0)
                lines.Add($"Overstap: {leg.From}");

            var mode = leg.IsBus ? "Vervangbus" : $"Trein {leg.TrainNumber}";
            lines.Add($"{mode} · {Time(leg.Departure)} → {Time(leg.Arrival)}");
            lines.AddRange(leg.StationNames);
        }

        if (!string.IsNullOrWhiteSpace(companionText))
            lines.Add(companionText);
        return string.Join("\n", lines);
    }

    public static string PlainTextDepartures(JourneyDetails[] journeys, string companionText, string reference)
    {
        var lines = new List<string> { "Vertrektijden", $"Kaart {reference}" };
        for (var index = 0; index < journeys.Length; index++)
            lines.Add(DepartureLine(journeys[index], index + 1));
        lines.Add("Kies een reisnummer om het traject te zien.");
        if (!string.IsNullOrWhiteSpace(companionText))
            lines.Add(companionText);
        return string.Join("\n", lines);
    }

    private static List<object> Route(JourneyDetails journey)
    {
        var first = journey.Legs[0];
        var last = journey.Legs[^1];
        var body = new List<object>
        {
            new { type = "TextBlock", text = $"{first.From} → {last.To}", size = "Large", weight = "Bolder", wrap = true }
        };

        for (var index = 0; index < journey.Legs.Length; index++)
        {
            var leg = journey.Legs[index];
            if (index > 0)
                body.Add(new { type = "TextBlock", text = $"Overstap: {leg.From}", wrap = true, separator = true });

            var mode = leg.IsBus ? "Vervangbus" : $"Trein {leg.TrainNumber}";
            body.Add(new
            {
                type = "TextBlock",
                text = $"{mode} · {Time(leg.Departure)} → {Time(leg.Arrival)}",
                weight = "Bolder",
                wrap = true
            });
            foreach (var station in leg.StationNames)
                body.Add(new { type = "TextBlock", text = station, wrap = true, spacing = "Small" });
        }

        return body;
    }

    private static List<object> Departures(JourneyDetails[] journeys, string reference)
    {
        var body = new List<object>
        {
            new { type = "TextBlock", text = "Vertrektijden", size = "Large", weight = "Bolder", wrap = true },
            new { type = "TextBlock", text = $"Kaart {reference}", wrap = true }
        };
        for (var index = 0; index < journeys.Length; index++)
            body.Add(new { type = "TextBlock", text = DepartureLine(journeys[index], index + 1), wrap = true });
        body.Add(new { type = "TextBlock", text = "Kies een reisnummer om het traject te zien.", wrap = true });
        return body;
    }

    private static string DepartureLine(JourneyDetails journey, int number)
    {
        var legs = journey.Legs;
        var first = legs[0];
        var last = legs[^1];
        return $"{number}. {first.From} → {last.To} · {Time(first.Departure)} → {Time(last.Arrival)} · Overstappen: {legs.Length - 1}";
    }

    private static string Time(DateTime value) => value.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
}
