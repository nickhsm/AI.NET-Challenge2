using System.Globalization;
using System.Text.RegularExpressions;

namespace TicketServiceBot.Core;

internal sealed record TimeWindow(
    string? DepartAfter = null,
    string? DepartBefore = null,
    string? ArriveAfter = null,
    string? ArriveBefore = null)
{
    private static readonly Regex RequestedTime = new(
        @"\b(?:(?<arrive>aankomst|aankomen|arrive|arrival)\s+)?(?<bound>na|after|vanaf|voor|before|tot|om|at)\s+(?<time>\d{1,2}:\d{2})\b",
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
    public static TimeWindow? ParseRequested(string input)
    {
        string? departAfter = null, departBefore = null, arriveAfter = null, arriveBefore = null;
        foreach (Match match in RequestedTime.Matches(input))
        {
            if (Normalize(match.Groups["time"].Value) is not { } time)
                continue;
            var arrive = match.Groups["arrive"].Success;
            switch (match.Groups["bound"].Value.ToLowerInvariant())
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

        var window = new TimeWindow(departAfter, departBefore, arriveAfter, arriveBefore);
        return window.HasTimeWindow ? window : null;
    }

    private static string? Normalize(string value) =>
        TryParseMinutes(value, out var minutes) ? $"{minutes / 60:00}:{minutes % 60:00}" : null;

    private static bool LowerBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseMinutes(actual, out var a) && TryParseMinutes(required, out var r) && a >= r);

    private static bool UpperBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseMinutes(actual, out var a) && TryParseMinutes(required, out var r) && a <= r);

    private static bool TryParseMinutes(string? value, out int minutes)
    {
        minutes = 0;
        var parts = value?.Split(':');
        if (parts is not { Length: 2 } ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
            hours is < 0 or > 46 || mins is < 0 or > 59)
            return false;
        minutes = hours * 60 + mins;
        return true;
    }
}
