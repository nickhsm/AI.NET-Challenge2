using System.Globalization;
using System.Text.RegularExpressions;

namespace TicketServiceBot.Core.Conversation;

internal sealed record TimeWindow(
    string? DepartAfter = null,
    string? DepartBefore = null,
    string? ArriveAfter = null,
    string? ArriveBefore = null)
{
    public const string AmbiguousDirectionPrompt = "Er is geen ticket gekocht. Bedoel je een vertrektijd of een aankomsttijd? Zeg bijvoorbeeld ‘Koop een dagticket na 08:00’ of ‘Koop een dagticket om 08:00 aan te komen’.";
    public const string InvalidTimePrompt = "Er is geen ticket gekocht. De opgegeven tijd is ongeldig of kan niet worden gecontroleerd. Zeg bijvoorbeeld ‘Koop een dagticket om 09:00 te vertrekken’ of ‘Koop een dagticket tussen 09:00 en 10:00’.";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Direction = @"(?:(?<arrive>aankomst|aankomen|arrival|(?:to\s+)?arrive|arriving)|(?<depart>vertrekken|vertrek|departure|(?:to\s+)?depart|departing))\s+";
    private const string Time = @"(?:[0-9]{1,2}:[0-9]{2}(?::[0-9]{1,2})?(?![\w:]|[.,][0-9])(?:\s+uur\b)?|[0-9]{1,2}\s+uur\b)";
    private const string DirectionSuffix = @"(?:\s+(?:(?<arriveAfter>aan\s+te\s+komen|aankomen|(?:to\s+)?arrive|arriving)|(?<departAfter>(?:te\s+)?(?:vertrekken|vertrek)|(?:to\s+)?depart|departing))\b)?";

    private static readonly Regex RequestedExpression = new(
        $@"\b(?:{Direction})?(?:(?:tussen|between)\s+(?<from>{Time})\s+(?:en|and)\s+(?<to>{Time})|(?<bound>na|after|vanaf|voor|before|tot|uiterlijk|by|om|at)\s+(?<time>{Time})){DirectionSuffix}",
        Options);

    private static readonly Regex UnparsedTime = new(
        @"[0-9]:|\b(?:[0-9]{1,2}\s*(?:u|uur|am|pm|o['’]clock)|[0-9]{1,2}[uh][0-9]{2}|" +
        @"(?:om|at|rond|around|vanaf|tegen|uiterlijk|by|tussen|between|after|before|na|voor|tot)\s+(?:[0-9]{1,2}(?![0-9])|half\b|kwart\b)|" +
        @"arriv(?:e|ing|al)|depart(?:ing|ure)?|aankomst|aankomen|aan\s+te\s+komen|vertrek(?:ken)?|" +
        @"[ap]\.?m|uur|o['’]clock|noon|midnight|middernacht|in\s+(?:the\s+(?:morning|afternoon|evening)|de\s+(?:ochtend|middag|avond))|" +
        @"'s\s+(?:ochtends|middags|avonds))\b", Options);

    public bool HasTimeWindow => DepartAfter is not null || DepartBefore is not null ||
        ArriveAfter is not null || ArriveBefore is not null;

    private bool HasExclusiveArrivalCutoff { get; init; }

    public string? ConstrainArrivalBefore(string? lower, string? upper) =>
        HasExclusiveArrivalCutoff &&
        (lower is null || UpperBoundSatisfied(lower, ArriveBefore)) &&
        (upper is null || (TryParseTime(upper, out _) && !UpperBoundSatisfied(upper, ArriveBefore)))
            ? ArriveBefore
            : upper;

    public bool IsExactDeparture => TryParseTime(DepartAfter, out var after) &&
        TryParseTime(DepartBefore, out var before) && after == before;

    // True when every journey matching this window also falls inside the requested window.
    public bool IsWithin(TimeWindow window) =>
        LowerBoundSatisfied(DepartAfter, window.DepartAfter) &&
        UpperBoundSatisfied(DepartBefore, window.DepartBefore, !IsExactDeparture || window.IsExactDeparture) &&
        LowerBoundSatisfied(ArriveAfter, window.ArriveAfter) &&
        UpperBoundSatisfied(ArriveBefore, window.ArriveBefore);

    // shortcut: supports explicit Dutch/English bounds and asks for clarification on unrecognized clock notation.
    public static (TimeWindow? Window, bool Ambiguous, bool Invalid) ParseRequested(string input)
    {
        string? departAfter = null, departBefore = null, arriveAfter = null, arriveBefore = null;
        var ambiguous = false;
        var unqualified = false;
        var exclusiveDepartureCutoff = false;
        var exclusiveArrivalCutoff = false;
        var invalid = UnparsedTime.IsMatch(WithoutExpressions(input));
        foreach (Match match in RequestedExpression.Matches(input))
        {
            var arrive = match.Groups["arrive"].Success || match.Groups["arriveAfter"].Success;
            var depart = match.Groups["depart"].Success || match.Groups["departAfter"].Success;
            unqualified |= !arrive && !depart;
            var bound = match.Groups["bound"].Value.ToLowerInvariant();
            if (!arrive && bound is ("uiterlijk" or "by"))
            {
                invalid = true;
                continue;
            }
            if ((arrive && depart) || (!arrive && !depart && bound is "om" or "at"))
            {
                ambiguous = true;
                continue;
            }
            var lower = match.Groups["from"].Success ? match.Groups["from"].Value :
                bound is "voor" or "before" or "tot" or "uiterlijk" or "by" ? null : match.Groups["time"].Value;
            var upper = match.Groups["to"].Success ? match.Groups["to"].Value :
                bound is "na" or "after" or "vanaf" ? null : match.Groups["time"].Value;
            if (arrive)
            {
                exclusiveArrivalCutoff |= bound is "voor" or "before";
                invalid |= !TrySetBound(ref arriveAfter, lower);
                invalid |= !TrySetBound(ref arriveBefore, upper);
            }
            else
            {
                exclusiveDepartureCutoff |= upper is not null && bound is not ("om" or "at");
                invalid |= !TrySetBound(ref departAfter, lower);
                invalid |= !TrySetBound(ref departBefore, upper);
            }
        }

        if (exclusiveArrivalCutoff)
        {
            // The timetable accepts inclusive bounds with one-second resolution.
            if (TryParseTime(arriveBefore, out var cutoff) && cutoff > 0)
                arriveBefore = FormatTime(cutoff - 1);
            else
                invalid = true;
        }

        invalid |= (departBefore is not null && !LowerBoundSatisfied(departBefore, departAfter)) ||
                   (exclusiveDepartureCutoff && departBefore == departAfter) ||
                   (arriveBefore is not null && !LowerBoundSatisfied(arriveBefore, arriveAfter));
        ambiguous |= unqualified && (arriveAfter is not null || arriveBefore is not null);
        var window = new TimeWindow(departAfter, departBefore, arriveAfter, arriveBefore)
        {
            HasExclusiveArrivalCutoff = exclusiveArrivalCutoff
        };
        return (window.HasTimeWindow ? window : null, ambiguous, invalid);
    }

    public static string WithoutExpressions(string input) => RequestedExpression.Replace(input, " ");

    public static string TrimTrailingExpressions(string input)
    {
        foreach (Match match in RequestedExpression.Matches(input).Reverse())
        {
            if (match.Index == 0 || !char.IsWhiteSpace(input[match.Index - 1]) ||
                !input.AsSpan(match.Index + match.Length).Trim().IsEmpty)
                break;
            input = input[..match.Index].TrimEnd();
        }
        return input;
    }

    private static bool TrySetBound(ref string? bound, string? value)
    {
        if (value is null)
            return true;

        var clock = value.EndsWith("uur", StringComparison.OrdinalIgnoreCase) ? value[..^3].TrimEnd() : value;
        var normalized = Normalize(clock.Contains(':') ? clock : clock + ":00");
        if (normalized is null || (bound is not null && bound != normalized))
            return false;

        bound = normalized;
        return true;
    }

    private static string? Normalize(string value) =>
        TryParseTime(value, out var seconds) ? FormatTime(seconds) : null;

    private static string FormatTime(int seconds) =>
        $"{seconds / 3600:00}:{seconds / 60 % 60:00}" + (seconds % 60 == 0 ? "" : $":{seconds % 60:00}");

    private static bool LowerBoundSatisfied(string? actual, string? required) =>
        required is null || (TryParseTime(actual, out var a) && TryParseTime(required, out var r) && a >= r);

    private static bool UpperBoundSatisfied(string? actual, string? required, bool allowEqual = true) =>
        required is null || (TryParseTime(actual, out var a) && TryParseTime(required, out var r) &&
            (a < r || (allowEqual && a == r)));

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
