using System.Globalization;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core.AdaptiveCardBuilders;

internal static class StationCardBuilder
{
    public static string Build(StationDetails station, DateOnly today, bool textOnly, string companion)
    {
        var departures = station.Departures;
        var summary = departures.Length switch
        {
            0 => "Geen vertrekken om te tonen in de komende 24 uur.",
            1 => "Er vertrekt 1 trein in de komende 24 uur.",
            _ when station.HasMoreDepartures => $"Dit zijn de eerste {departures.Length} treinen die in de komende 24 uur vertrekken.",
            _ => $"Dit zijn de {departures.Length} treinen die in de komende 24 uur vertrekken."
        };
        var lines = new List<string> { "Vertrektijden", summary };
        foreach (var departure in departures)
        {
            var date = DateOnly.FromDateTime(departure.Departure);
            var clock = departure.Departure.ToString("HH:mm", CultureInfo.InvariantCulture);
            var when = date == today ? clock : date.DayNumber == today.DayNumber + 1
                ? $"Morgen {clock}"
                : departure.Departure.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
            lines.Add($"{when} · Trein {departure.TrainNumber} · {departure.Destination}");
        }

        lines.Add("Geschatte buurstations");
        lines.Add(station.EstimatedNeighbours.Length == 0
            ? "Geen geschatte buurstations beschikbaar."
            : string.Join(" · ", station.EstimatedNeighbours));

        if (textOnly)
            return string.Join("\n", new[] { station.Name }.Concat(lines).Append(companion).Where(line => line.Length > 0));

        var body = new List<object>
        {
            new { type = "TextBlock", text = station.Name, size = "Large", weight = "Bolder", wrap = true }
        };
        JourneyCardBuilder.AddStationPhoto(body, station.Photo, station.Name);
        body.AddRange(lines.Select(line => new { type = "TextBlock", text = line, wrap = true }));
        return JourneyCardBuilder.Serialize(body, companion);
    }
}
