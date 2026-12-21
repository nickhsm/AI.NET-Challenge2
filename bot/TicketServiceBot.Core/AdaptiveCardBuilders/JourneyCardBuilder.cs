using System.Globalization;
using System.Text.Json;

namespace TicketServiceBot.Core.AdaptiveCardBuilders;

internal static class JourneyCardBuilder
{
    public static string Build(JourneyDetails journey, string companionText)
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
            body.Add(new { type = "TextBlock", text = string.Join(" → ", leg.Stops), wrap = true });
        }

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

    private static string Time(DateTime value) => value.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
}
