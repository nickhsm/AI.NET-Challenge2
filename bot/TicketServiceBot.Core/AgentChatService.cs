using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using TicketServiceBot.Core.AdaptiveCardBuilders;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

public class AgentChatService(AIAgent agent, AccountToolbox accounts, AccountGuard guard, TimetableToolbox timetable)
{
    internal const string LoginPrompt = "Geef je e-mailadres op om in te loggen.";
    private const string LoginSucceeded = "Je bent ingelogd.";
    private const string InvalidEmail = "Ongeldig e-mailadres. Gebruik het formaat naam@voorbeeld.be.";
    private const string InvalidEmailPrompt = "Ongeldig e-mailadres. Geef een geldig e-mailadres op om in te loggen.";
    private const string BackendUnavailable = "De accountdienst is momenteel niet bereikbaar. Probeer het later opnieuw.";
    private const string ActionOutcomeUnknown = "De ticketdienst antwoordde niet op tijd. De actie is mogelijk wel uitgevoerd; controleer dat voordat je het opnieuw probeert.";
    private const string RetryInstructions = "Gebruik $retry om dezelfde aankoop opnieuw op te vragen.";
    private const string LoggedOut = "Je bent uitgelogd.";
    private const string Cancelled = "De actie is geannuleerd.";
    private const string LoginUsage = "Gebruik: $login <e-mailadres>.";
    private const string LogoutUsage = "Gebruik: $logout zonder argumenten.";
    private const string CancelUsage = "Gebruik: $cancel zonder argumenten.";
    private const string UnknownCommand = "Onbekend commando. Beschikbare commando's: $login, $inloggen, $logout, $uitloggen, $cancel, $annuleren.";
    private const string TicketListTooLarge = "De ticketlijst past niet in dit antwoord. Vraag je tickets afzonderlijk op.";

    private readonly ConcurrentDictionary<string, Lazy<Task<ChatSession>>> _sessions = new();

    public async Task<string> GetChatResponseAsync(string sessionId, string userInput)
    {
        var input = userInput.Trim();
        var session = await GetOrCreateSessionAsync(sessionId);

        await session.Gate.WaitAsync();
        try
        {
            if (session.AwaitingEmail && LooksLikeEmail(input))
                return await LoginAsync(session, input);

            if (TryParseCommand(input, out var command, out var argument))
                return await HandleCommandAsync(session, command, argument);

            if (session.AwaitingEmail)
            {
                if (session.PendingAction is { ToolName: TicketPurchase.ToolName, OutcomeUnknown: false })
                    session.PendingAction = null;
                return LoginPrompt;
            }

            var proposal = session.PurchaseProposal;
            session.PurchaseProposal = null;
            if (input.Equals(TicketPurchase.ConfirmPurchase, StringComparison.OrdinalIgnoreCase))
                return proposal is null
                    ? TicketPurchase.OptInPrompt
                    : await BuyAsync(session, proposal);

            async Task<string> RunAgentAsync()
            {
                using var _ = guard.UseSession(session);
                return (await agent.RunAsync(input, session.AgentSession)).Text;
            }

            var purchaseRequested = TicketPurchase.StartsPurchaseInstruction(input);
            var (agreedWindow, ambiguousTime, invalidTime) = TimeWindow.ParseRequested(TicketPurchase.WithoutDates(input));
            var timePrompt = invalidTime ? TimeWindow.InvalidTimePrompt :
                ambiguousTime ? TimeWindow.AmbiguousDirectionPrompt : null;
            if (purchaseRequested && timePrompt is not null)
                return timePrompt;

            var (cardRequested, textOnly) = RequestsTimetableCard(input);
            session.TicketListRequested = false;
            var reply = await timetable.RunJourneyTurnAsync(
                RunAgentAsync, cardRequested, textOnly, purchaseRequested, session.Timetable, agreedWindow, input, timePrompt);
            if (session.AwaitingEmail)
                return LoginPrompt;

            if (reply.Purchase is { } purchase)
            {
                if (purchase.IsPurchaseCommand(input, requireExactItinerary: true))
                    return await BuyAsync(session, purchase);

                session.PurchaseProposal = purchase;
                return purchase.ProposalPrompt();
            }

            string? ticketReply = null;
            if (session.TicketListRequested)
            {
                var ticketBudget = reply.JourneyAttempted ? (int?)null : JourneyCardBuilder.MaxResponseLength;
                ticketReply = await RunAccountActionAsync(session,
                    new PendingAction(TicketToolbox.ToolName, JsonSerializer.SerializeToElement(new { })),
                    ticketListBudget: ticketBudget);
            }

            if (reply.CardJourneys is not { } journeys)
            {
                if (ticketReply is null)
                    return PlainText(reply.Text);
                var text = !reply.JourneyAttempted || IsAdaptiveCard(reply.Text) ? "" : reply.Text;
                if (ticketReply.Length == 0)
                    return PlainText($"{text}\n{TicketListTooLarge}");
                if (string.IsNullOrWhiteSpace(text))
                    return ticketReply;
                var combined = PlainText($"{text}\n{ticketReply}");
                return combined.Length <= JourneyCardBuilder.MaxResponseLength
                    ? combined : PlainText($"{text}\n{TicketListTooLarge}");
            }

            var companion = IsAdaptiveCard(reply.Text) ? "" : reply.Text;
            string WithTickets(string ticketText) => string.IsNullOrWhiteSpace(companion)
                ? ticketText : $"{companion}\n{ticketText}";
            if (reply.Departures is { } departures)
            {
                var reference = Guid.NewGuid().ToString("N");
                (string Response, int Shown, bool CompanionIncluded) Render(string text) => reply.TextOnly
                    ? (PlainText(JourneyCardBuilder.PlainTextDepartures(journeys, reply.SelectionUnconfirmed, text, reference)), journeys.Length, true)
                    : JourneyCardBuilder.BuildDepartures(journeys, departures.Total ?? journeys.Length,
                        reply.SelectionUnconfirmed, text, reference);
                var (response, shown, included) = Render(ticketReply is null ? companion : WithTickets(ticketReply));
                if (ticketReply is not null && (!included || response.Length > JourneyCardBuilder.MaxResponseLength))
                {
                    (response, shown, included) = Render(WithTickets(TicketListTooLarge));
                    if (!included || response.Length > JourneyCardBuilder.MaxResponseLength)
                        (response, shown, _) = Render(TicketListTooLarge);
                }
                if (shown > 0)
                    session.Timetable.Remember(reference, departures, journeys.AsSpan(0, shown));
                return response;
            }

            string RenderRoute(string text) => reply.TextOnly
                ? PlainText(JourneyCardBuilder.PlainText(journeys[0], text))
                : JourneyCardBuilder.BuildRoute(journeys[0], text);
            var route = RenderRoute(ticketReply is null ? companion : WithTickets(ticketReply));
            if (ticketReply is null || route.Length <= JourneyCardBuilder.MaxResponseLength)
                return route;
            route = RenderRoute(WithTickets(TicketListTooLarge));
            return route.Length <= JourneyCardBuilder.MaxResponseLength ? route : RenderRoute(TicketListTooLarge);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private async Task<string> HandleCommandAsync(ChatSession session, string command, string argument)
    {
        var hasArgument = argument.Length > 0;
        var hasMultipleArguments = argument.Any(char.IsWhiteSpace);

        switch (command.ToLowerInvariant())
        {
            case "$login":
            case "$inloggen":
                if (!hasArgument)
                {
                    session.AwaitingEmail = true;
                    return LoginPrompt;
                }

                if (hasMultipleArguments)
                    return LoginUsage;

                return await LoginAsync(session, argument);

            case "$logout":
            case "$uitloggen":
                if (hasArgument)
                    return LogoutUsage;

                session.AccountId = null;
                session.AwaitingEmail = false;
                session.PendingAction = null;
                session.PurchaseProposal = null;
                return LoggedOut;

            case "$cancel":
            case "$annuleren":
                if (hasArgument)
                    return CancelUsage;

                session.AwaitingEmail = false;
                session.PendingAction = null;
                session.PurchaseProposal = null;
                return Cancelled;

            case "$retry":
                if (hasArgument)
                    return "Gebruik: $retry zonder argumenten.";
                if (session.AccountId is not Guid accountId || session.AwaitingEmail)
                    return LoginPrompt;
                if (!session.UnresolvedPurchases.TryGetValue(accountId, out var purchase))
                    return "Er is geen aankoop voor dit account om opnieuw op te vragen.";

                session.PurchaseProposal = null;
                return await RunAccountActionAsync(session, purchase, retryPurchase: true);

            default:
                return UnknownCommand;
        }
    }

    private async Task<string> LoginAsync(ChatSession session, string email)
    {
        var wasAwaiting = session.AwaitingEmail;
        var result = await accounts.LoginAsync(email);
        if (result.Status == AccountToolbox.LoginStatus.Success)
        {
            session.AccountId = result.AccountId;
            session.AwaitingEmail = false;

            if (session.PendingAction is { OutcomeUnknown: true })
            {
                session.PendingAction = null;
                return ActionOutcomeUnknown;
            }

            if (session.PendingAction is { } pending)
                return await RunAccountActionAsync(session, pending);

            return LoginSucceeded;
        }

        if (result.Status == AccountToolbox.LoginStatus.InvalidEmail)
            return wasAwaiting ? InvalidEmailPrompt : InvalidEmail;

        return BackendUnavailable;
    }

    private Task<string> BuyAsync(ChatSession session, TicketPurchase purchase) =>
        RunAccountActionAsync(session, new PendingAction(TicketPurchase.ToolName, purchase.ToRequest(Guid.CreateVersion7())));

    private async Task<string> RunAccountActionAsync(ChatSession session, PendingAction action, bool retryPurchase = false,
        int? ticketListBudget = JourneyCardBuilder.MaxResponseLength)
    {
        var buyer = action.ToolName == TicketPurchase.ToolName ? session.AccountId : null;
        if (buyer is { } accountId && !retryPurchase && session.UnresolvedPurchases.ContainsKey(accountId))
        {
            session.PendingAction = null;
            return RetryInstructions;
        }

        AccountGuard.ToolResult result;
        try
        {
            using var _ = guard.UseSession(session);
            result = await guard.CallAsync(action.ToolName, action.Arguments);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            if (action.ToolName == TicketToolbox.ToolName)
            {
                session.PendingAction = null;
                return TicketToolbox.Unavailable;
            }
            if (buyer is { } uncertainBuyer)
            {
                session.UnresolvedPurchases[uncertainBuyer] = action;
                return $"{ActionOutcomeUnknown} {RetryInstructions}";
            }

            session.PendingAction = action with { OutcomeUnknown = true };
            return ActionOutcomeUnknown;
        }

        if (session.AwaitingEmail)
        {
            // A retry can only be sent explicitly by the account that made the original purchase.
            if (retryPurchase)
                session.PendingAction = null;
            return LoginPrompt;
        }

        if (action.ToolName == TicketToolbox.ToolName)
            return TicketToolbox.FormatResult(result, ticketListBudget);

        if (buyer is { } ticketBuyer)
        {
            var message = TicketPurchase.FormatResult(result, retryPurchase, out var retryable);
            if (retryable)
            {
                session.UnresolvedPurchases[ticketBuyer] = action;
                return $"{message} {RetryInstructions}";
            }

            session.UnresolvedPurchases.Remove(ticketBuyer);
            return message;
        }

        var outcome = result.IsSuccess
            ? $"De actie '{action.ToolName}' is al uitgevoerd en gaf dit resultaat: {result.Body}."
            : $"De actie '{action.ToolName}' is mislukt en gaf dit resultaat: {result.Body}.";

        try
        {
            var response = await agent.RunAsync(
                outcome + " Vat het resultaat in het Nederlands samen voor de gebruiker en voer de actie niet opnieuw uit.",
                session.AgentSession,
                new ChatClientAgentRunOptions(new ChatOptions { ToolMode = ChatToolMode.None }));
            return PlainText(response.Text);
        }
        catch (Exception)
        {
            return outcome;
        }
    }

    private Task<ChatSession> GetOrCreateSessionAsync(string sessionId)
    {
        var lazy = _sessions.GetOrAdd(
            sessionId,
            _ => new Lazy<Task<ChatSession>>(async () => new ChatSession(await agent.CreateSessionAsync())));
        return lazy.Value;
    }

    // shortcut: match explicit Dutch and English wording; use the model's asCard for other phrasings.
    private static (bool CardRequested, bool TextOnly) RequestsTimetableCard(string input)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string negation = @"\b(?:niet|geen|not|no|zonder|without)\s+(?:(?:in|als|as|using|een|de|het|an?|the)\s+)*";
        const string plainText = @"\b(?:plain[ -]?text|text[ -]?only|(?:gewone|platte)\s+tekst|als\s+tekst|in\s+tekst|(?:alleen|enkel|only)\s+(?:gewone\s+|plain\s+)?(?:tekst|text)|(?:tekst|text)\s+only)\b";
        var negatedPlainText = $@"{negation}{plainText}";
        var ruledOutPlainText = Regex.IsMatch(input, negatedPlainText, options);

        if (Regex.IsMatch(input, $@"{negation}(?:adaptive[ -]cards?|kaart(?:en)?|cards?)\b", options)
            || Regex.IsMatch(Regex.Replace(input, negatedPlainText, "", options), plainText, options))
            return (false, true);

        return (ruledOutPlainText
                || Regex.IsMatch(input,
                    @"\b(?:tussenstops|(?:waar|welke stations)\s+[^.!?]*\b(?:stopt|stoppen|halt houdt)|(?:where|which stations)\s+[^.!?]*\bstops?)\b", options)
                || Regex.IsMatch(input,
                    @"\b(?:in|als|as|using|met|with|into|toon|show|maak|make|create|geef|give)\s+(?:(?:een|de|an?|the)\s+)?adaptive[ -]cards?\b", options),
                false);
    }

    // GatewayBot can interpret a JSON object in Reply as a card; model text must not take that path.
    private static string PlainText(string text) => IsAdaptiveCard(text) ? $"Tekst: {text}" : text;

    private static bool IsAdaptiveCard(string text)
    {
        if (!text.AsSpan().TrimStart().StartsWith("{"))
            return false;

        try
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String && type.ValueEquals("AdaptiveCard");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool LooksLikeEmail(string input) =>
        input.Contains('@') && !input.Any(char.IsWhiteSpace);

    private static bool TryParseCommand(string input, out string command, out string argument)
    {
        if (!input.StartsWith('$'))
        {
            command = "";
            argument = "";
            return false;
        }

        var end = 0;
        while (end < input.Length && !char.IsWhiteSpace(input[end]))
            end++;

        command = input[..end];
        argument = input[end..].Trim();
        return true;
    }

}
