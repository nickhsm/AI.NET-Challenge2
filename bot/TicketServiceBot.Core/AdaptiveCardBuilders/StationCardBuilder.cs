using System.Globalization;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core.AdaptiveCardBuilders;

internal static class StationCardBuilder
{
    public static string Build(StationDetails station, DateOnly today, bool textOnly, string companion)
    {
        const string departuresTitle = "Vertrektijden";
        const string neighboursTitle = "Geschatte buurstations";
        var departures = station.Departures;
        var summary = (station.DepartureCoverage, departures.Length) switch
        {
            ("full", 0) => "Geen vertrekken om te tonen in de komende 24 uur.",
            ("full", 1) => "Er vertrekt 1 trein in de komende 24 uur.",
            ("full", _) when station.HasMoreDepartures => $"Dit zijn de eerste {departures.Length} treinen die in de komende 24 uur vertrekken.",
            ("full", _) => $"Dit zijn de {departures.Length} treinen die in de komende 24 uur vertrekken.",
            ("partial", 0) => "De dienstregeling is maar voor een deel van de komende 24 uur beschikbaar. In dat deel zijn geen vertrekken gevonden.",
            ("partial", _) => "De dienstregeling is maar voor een deel van de komende 24 uur beschikbaar. Hieronder staan de vertrekken die we kunnen tonen.",
            (_, 0) => "De dienstregeling is niet beschikbaar voor de komende 24 uur.",
            _ => "De dienstregeling is niet bevestigd voor de volledige komende 24 uur. Hieronder staan de vertrekken die we kunnen tonen."
        };
        var departureItems = new List<string>();
        foreach (var departure in departures)
        {
            var date = DateOnly.FromDateTime(departure.Departure);
            var clock = departure.Departure.ToString("HH:mm", CultureInfo.InvariantCulture);
            var when = date == today ? clock : date.DayNumber == today.DayNumber + 1
                ? $"Morgen {clock}"
                : departure.Departure.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
            departureItems.Add($"- {when} · Trein {departure.TrainNumber} · {departure.Destination}");
        }
        var departureList = string.Join("\n", departureItems);
        var neighbours = station.EstimatedNeighbours.Length == 0
            ? "Geen geschatte buurstations beschikbaar."
            : string.Join("\n", station.EstimatedNeighbours.Select(name => $"- {name}"));

        if (textOnly)
        {
            string[] lines = [station.Name, departuresTitle, summary, departureList, neighboursTitle, neighbours, companion];
            return string.Join("\n", lines.Where(line => line.Length > 0));
        }

        var body = new List<object> { Title(station.Name, "Large") };
        JourneyCardBuilder.AddStationPhoto(body, station.Photo, station.Name, size: "stretch");
        body.Add(Title(departuresTitle, "Medium"));
        body.Add(new { type = "TextBlock", text = summary, wrap = true });
        if (departureList.Length > 0)
            body.Add(new { type = "TextBlock", text = departureList, wrap = true });
        body.Add(Title(neighboursTitle, "Medium"));
        body.Add(new { type = "TextBlock", text = neighbours, wrap = true });
        return JourneyCardBuilder.Serialize(body, companion);
    }

    private static object Title(string text, string size) =>
        new { type = "TextBlock", text, size, weight = "Bolder", wrap = true };
}
