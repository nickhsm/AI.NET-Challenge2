using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TicketServiceBot.Core.Models;

namespace TicketServiceBot.Core.AdaptiveCardBuilders;

internal static class JourneyCardBuilder
{
    // Leave room for the Teams activity envelope under its 100 KB message limit.
    internal const int MaxResponseLength = 80 * 1024 / sizeof(char);
    private const string SelectionUnconfirmed = "Ik kon de gekozen reis niet bevestigen op basis van de bijgewerkte vertrektijden.";

    public static string BuildRoute(JourneyDetails journey, string companionText) =>
        Serialize(Route(journey), companionText);

    public static (string Card, int Shown, bool CompanionIncluded) BuildDepartures(
        JourneyDetails[] journeys, int total, bool selectionUnconfirmed, string companionText, string reference)
    {
        total = Math.Max(total, journeys.Length);
        string Page(int shown) => Serialize(Departures(journeys, shown, total - shown, selectionUnconfirmed, reference), companionText);

        var companionIncluded = true;
        if (Page(1).Length > MaxResponseLength)
        {
            companionText = "";
            companionIncluded = false;
        }

        var full = Page(journeys.Length);
        if (full.Length <= MaxResponseLength)
            return (full, journeys.Length, companionIncluded);

        var best = Page(0);
        var low = 1;
        var high = journeys.Length - 1;
        while (low <= high)
        {
            var shown = low + (high - low) / 2;
            var card = Page(shown);
            if (card.Length <= MaxResponseLength)
            {
                best = card;
                low = shown + 1;
            }
            else
            {
                high = shown - 1;
            }
        }

        return (best, high, companionIncluded);
    }

    internal static string Serialize(List<object> body, string companionText)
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

    public static (string Text, int Shown, bool CompanionIncluded) PlainTextDepartures(
        JourneyDetails[] journeys, int total, bool selectionUnconfirmed, string companionText, string reference)
    {
        total = Math.Max(total, journeys.Length);
        string Page(int shown)
        {
            var lines = new List<string> { "Vertrektijden" };
            if (shown > 0)
                lines.Add($"Kaart {reference}");
            if (selectionUnconfirmed)
                lines.Add(SelectionUnconfirmed);
            for (var index = 0; index < shown; index++)
                lines.Add(DepartureLine(journeys[index], index + 1));
            if (total > shown)
                lines.Add(OmittedDepartures(total - shown));
            if (shown > 0)
                lines.Add("Kies een reisnummer om het traject te zien.");
            if (!string.IsNullOrWhiteSpace(companionText))
                lines.Add(companionText);
            return string.Join("\n", lines);
        }

        var companionIncluded = true;
        if (Page(0).Length > MaxResponseLength)
        {
            companionText = "";
            companionIncluded = false;
        }
        var low = 0;
        var high = journeys.Length;
        while (low < high)
        {
            var shown = low + (high - low + 1) / 2;
            if (Page(shown).Length <= MaxResponseLength)
                low = shown;
            else
                high = shown - 1;
        }
        return (Page(low), low, companionIncluded);
    }

    private static List<object> Route(JourneyDetails journey)
    {
        var first = journey.Legs[0];
        var last = journey.Legs[^1];
        var date = first.Departure.Date;
        var body = new List<object>
        {
            new { type = "TextBlock", text = $"{first.From} → {last.To}", size = "Large", weight = "Bolder", wrap = true }
        };

        for (var index = 0; index < journey.Legs.Length; index++)
        {
            var leg = journey.Legs[index];
            var mode = leg.IsBus ? "Vervangbus" : $"Trein {leg.TrainNumber}";
            var departure = index == 0 ? $"● {leg.From}" : $"● Overstap: {leg.From}";
            body.Add(TimelineRow(leg.Departure, date, departure, mode, emphasis: true, separator: index > 0,
                showDate: index == 0));
            if (index == 0)
                AddStationPhoto(body, journey.DeparturePhoto, $"Vertrek: {first.From}");

            var times = leg.IntermediateArrivalTimes;
            for (var stop = 1; stop < leg.StationNames.Length - 1; stop++)
            {
                var time = times?.Length == leg.StationNames.Length - 2 ? times[stop - 1] : (DateTime?)null;
                body.Add(TimelineRow(time, date, $"○ {leg.StationNames[stop]}"));
            }

            var isFinal = index == journey.Legs.Length - 1;
            body.Add(TimelineRow(leg.Arrival, date, $"{(isFinal ? "●" : "○")} {leg.To}", emphasis: isFinal));
        }

        AddStationPhoto(body, journey.ArrivalPhoto, $"Aankomst: {last.To}");
        return body;
    }

    private static object TimelineRow(DateTime? time, DateTime date, string station, string? service = null,
        bool emphasis = false, bool separator = false, bool showDate = false)
    {
        var weight = emphasis ? "bolder" : "default";
        var label = time is { } value
            ? value.ToString(value.Date == date && !showDate ? "HH:mm" : "dd/MM HH:mm", CultureInfo.InvariantCulture)
            : "";
        var stationItems = new List<object> { new { type = "TextBlock", text = station, weight, wrap = true } };
        if (service is not null)
            stationItems.Add(new { type = "TextBlock", text = service, spacing = "none", isSubtle = true, wrap = true });

        return new
        {
            type = "ColumnSet",
            spacing = "small",
            separator,
            columns = new object[]
            {
                new { type = "Column", width = 2, items = new[] { new { type = "TextBlock", text = label, weight, wrap = true } } },
                new { type = "Column", width = 7, items = stationItems }
            }
        };
    }

    internal static void AddStationPhoto(List<object> body, JourneyPhoto? photo, string endpoint, string size = "large")
    {
        if (photo is null || HttpsUrl(photo.ImageUrl) is not { } url)
            return;

        var altText = photo.Credit is null ? $"Treinafbeelding · {endpoint}" : $"Stationsfoto · {endpoint}";
        body.Add(new { type = "Image", url, altText, size });
        if (photo.Credit is not { } credit)
            return;

        var source = CreditLink(credit.Title, credit.SourceUrl);
        var author = EscapeMarkdown(string.IsNullOrWhiteSpace(credit.PreferredAttribution)
            ? credit.Author : credit.PreferredAttribution);
        var license = CreditLink(credit.License, credit.LicenseUrl);
        var edits = credit.Changes == "none" ? "" : $" · Bewerking: {EscapeMarkdown(credit.Changes)}";
        body.Add(new { type = "TextBlock", text = $"Foto ({EscapeMarkdown(endpoint)}): {source} · {author} · {license}{edits}", wrap = true });
    }

    private static string CreditLink(string text, string? url) => HttpsUrl(url) is { } https
        ? $"[{EscapeMarkdown(text)}]({https.Replace("(", "%28").Replace(")", "%29")})"
        : EscapeMarkdown(text);

    private static string EscapeMarkdown(string text) =>
        Regex.Replace(text.ReplaceLineEndings(" "), @"[\\`*_{}\[\]<>]", @"\$0");

    private static string? HttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? uri.AbsoluteUri : null;

    private static List<object> Departures(JourneyDetails[] journeys, int shown, int omitted, bool selectionUnconfirmed, string reference)
    {
        var body = new List<object>
        {
            new { type = "TextBlock", text = "Vertrektijden", size = "Large", weight = "Bolder", wrap = true }
        };
        if (shown > 0)
            body.Add(new { type = "TextBlock", text = $"Kaart {reference}", isSubtle = true, wrap = true });
        if (selectionUnconfirmed)
            body.Add(new { type = "TextBlock", text = SelectionUnconfirmed, wrap = true });
        for (var index = 0; index < shown; index++)
            body.Add(new { type = "TextBlock", text = DepartureLine(journeys[index], index + 1), wrap = true });
        if (omitted > 0)
            body.Add(new { type = "TextBlock", text = OmittedDepartures(omitted), wrap = true });
        if (shown > 0)
            body.Add(new { type = "TextBlock", text = "Kies een reisnummer om het traject te zien.", wrap = true });
        return body;
    }

    private static string OmittedDepartures(int count) =>
        $"Niet getoond: {count}. Verfijn je zoekopdracht om andere vertrektijden te zien.";

    private static string DepartureLine(JourneyDetails journey, int number)
    {
        var legs = journey.Legs;
        var first = legs[0];
        var last = legs[^1];
        return $"{number}. {first.From} → {last.To} · {Time(first.Departure)} → {Time(last.Arrival)} · Overstappen: {legs.Length - 1}";
    }

    private static string Time(DateTime value) => value.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
}
