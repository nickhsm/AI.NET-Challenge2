using System.Globalization;
using System.Text.RegularExpressions;

namespace TicketServiceBot.Core;

internal sealed record TimeWindow(
    string? DepartAfter = null,
    string? DepartBefore = null,
    string? ArriveAfter = null,
    string? ArriveBefore = null)
{
    public const string AmbiguousDirectionPrompt = "Er is geen ticket gekocht. Bedoel je een vertrektijd of een aankomsttijd? Zeg bijvoorbeeld ‘Koop een dagticket na 08:00’ of ‘Koop een dagticket om 08:00 aan te komen’.";
    public const string InvalidTimePrompt = "Er is geen ticket gekocht. De opgegeven tijd is ongeldig of kan niet worden gecontroleerd. Zeg bijvoorbeeld ‘Koop een dagticket om 09:00 te vertrekken’ of ‘Koop een dagticket tussen 09:00 en 10:00’.";

    private static readonly Regex RequestedTime = new(
        @"\b(?:(?<arrive>aankomst|aankomen|arrival|arrive)\s+|(?<depart>vertrekken|vertrek|departure|depart)\s+)?(?<bound>na|after|vanaf|voor|before|tot|om|at)\s+(?<time>\d{1,2}:\d{2}(?::\d{1,2})?)\b(?:\s+uur)?(?:\s+(?<arriveAfter>aan\s+te\s+komen|aankomen)|(?:\s+(?<departAfter>(?:te\s+)?(?:vertrekken|vertrek|depart))))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex RequestedRange = new(
        @"\b(?:(?<arrive>aankomst|aankomen|arrival|arrive)\s+)?(?:tussen|between)\s+(?<from>\d{1,2}:\d{2}(?::\d{1,2})?)\b(?:\s+uur)?\s+(?:en|and)\s+(?<to>\d{1,2}:\d{2}(?::\d{1,2})?)\b(?:\s+uur)?(?:\s+(?<arriveAfter>aan\s+te\s+komen|aankomen)|(?:\s+(?<departAfter>(?:te\s+)?(?:vertrekken|vertrek|depart))))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public bool HasTimeWindow => DepartAfter is not null || DepartBefore is not null ||
        ArriveAfter is not null || ArriveBefore is not null;

    // True when every journey matching this window also falls inside the requested window.
    public bool IsWithin(TimeWindow window) =>
        LowerBoundSatisfied(DepartAfter, window.DepartAfter) &&
        UpperBoundSatisfied(DepartBefore, window.DepartBefore) &&
        LowerBoundSatisfied(ArriveAfter, window.ArriveAfter) &&
        UpperBoundSatisfied(ArriveBefore, window.ArriveBefore);

    // shortcut: recognizes explicit Dutch/English time bounds; unparsed phrasings use the stricter no-window rule.
    public static (TimeWindow? Window, bool Ambiguous, bool Invalid) ParseRequested(string input)
    {
        string? departAfter = null, departBefore = null, arriveAfter = null, arriveBefore = null;
        var ambiguous = false;
        var invalid = false;
        foreach (Match match in RequestedTime.Matches(input))
        {
            if (Normalize(match.Groups["time"].Value) is not { } time)
            {
                invalid = true;
                continue;
            }
            var arrive = match.Groups["arrive"].Success || match.Groups["arriveAfter"].Success;
            var depart = match.Groups["depart"].Success || match.Groups["departAfter"].Success;
            var bound = match.Groups["bound"].Value.ToLowerInvariant();
            if ((arrive && depart) || (!arrive && !depart && bound is "om" or "at"))
            {
                ambiguous = true;
                continue;
            }
            switch (bound)
            {
                case "na" or "after" or "vanaf":
                    if (arrive) arriveAfter = time;
                    else departAfter = time;
                    break;
                case "voor" or "before" or "tot":
                    if (arrive) arriveBefore = time;
                    else departBefore = time;
                    break;
                default:
                    if (arrive)
                    {
                        arriveAfter = time;
                        arriveBefore = time;
                    }
                    else
                    {
                        departAfter = time;
                        departBefore = time;
                    }
                    break;
            }
        }

        foreach (Match match in RequestedRange.Matches(input))
        {
            if (Normalize(match.Groups["from"].Value) is not { } from ||
                Normalize(match.Groups["to"].Value) is not { } to)
            {
                invalid = true;
                continue;
            }
            var arrive = match.Groups["arrive"].Success || match.Groups["arriveAfter"].Success;
            var depart = match.Groups["departAfter"].Success;
            if (arrive && depart)
            {
                ambiguous = true;
                continue;
            }
            if (arrive)
            {
                arriveAfter = from;
                arriveBefore = to;
            }
            else
            {
                departAfter = from;
                departBefore = to;
            }
        }

        var window = new TimeWindow(departAfter, departBefore, arriveAfter, arriveBefore);
        return (window.HasTimeWindow ? window : null, ambiguous, invalid);
    }

    private static string? Normalize(string value) =>
        TryParseTime(value, out var seconds)
            ? $"{seconds / 3600:00}:{seconds / 60 % 60:00}" + (seconds % 60 == 0 ? "" : $":{seconds % 60:00}")
            : null;

    private static bool LowerBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseTime(actual, out var a) && TryParseTime(required, out var r) && a >= r);

    private static bool UpperBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseTime(actual, out var a) && TryParseTime(required, out var r) && a <= r);

    private static bool TryParseTime(string? value, out int seconds)
    {
        seconds = 0;
        var parts = value?.Split(':');
        if (parts is not { Length: 2 or 3 } ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
            hours is < 0 or > 46 || mins is < 0 or > 59)
            return false;
        var secs = 0;
        if (parts.Length == 3 &&
            (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out secs) || secs is < 0 or > 59))
            return false;
        seconds = hours * 3600 + mins * 60 + secs;
        return true;
    }
}
