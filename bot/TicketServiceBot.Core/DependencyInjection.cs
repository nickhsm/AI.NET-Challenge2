using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddTicketServiceChatbot(
        this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();

            var baseUrl = config["TicketService:BaseUrl"]
                          ?? throw new InvalidOperationException(
                              "TicketService:BaseUrl is not configured. Set it in appsettings or with 'dotnet user-secrets set TicketService:BaseUrl <url>'.");

            return new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) };
        });
        services.AddSingleton<TimetableToolbox>();
        services.AddSingleton<AccountToolbox>();
        services.AddSingleton<AccountGuard>();

        services.AddSingleton<IChatClient>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();

            var apiKey = config["OpenAI:ApiKey"]
                         ?? throw new InvalidOperationException(
                             "OpenAI:ApiKey is not configured. Set it with 'dotnet user-secrets set OpenAI:ApiKey <key>'.");

            var client = new OpenAIClient(apiKey);

            return client
                .GetChatClient("gpt-4o-mini")
                .AsIChatClient();
        });

        services.AddSingleton<AIAgent>(sp =>
        {
            var chatClient = sp.GetRequiredService<IChatClient>();

            string instructions = """
                                  Je bent de virtuele assistent van TicketService, een dienst die mensen helpt met het kopen en wijzigen van treintickets in België.

                                  - Antwoord altijd in het Nederlands, ook als de gebruiker een andere taal gebruikt.
                                  - Antwoord in gewone tekst (geen JSON).
                                  - Vraag altijd eerst currentDateTime op voordat je een relatieve datum zoals "volgende maandag" omzet. Gebruik de datum die daar staat; reken zelf geen dagen bij.
                                  - Noemt die een tijd, gebruik die dan in het tijdveld dat bij de vraag past: departAfter (vanaf die tijd vertrekken), departBefore (voor die tijd vertrekken), arriveAfter (na die tijd aankomen) of arriveBefore (voor die tijd aankomen). Vraagt die naar een andere datum zonder tijd of naar de hele dag, laat departAfter dan weg.
                                  - The tool currentDateTime also returns the current Belgian time. If the traveller gives neither a date nor a time, or wants to leave now, as soon as possible or on the next train, call findJourneys with only the exact from and to stations. In this case the tool uses the current Belgian date and time; do not pass a guessed date or a time from the chat client's timezone. Carry the traveller's intent across follow-ups: if they asked to leave as soon as possible and then say "Vandaag", filter out departures that have already left. For requests explicitly limited to today, call currentDateTime and pass today's date and current Belgian time as departAfter unless they gave a time or asked for the whole day. An unrestricted next-train search checks tomorrow if today is empty or outside coverage; if today's coverage is unknown but tomorrow has a departure, report tomorrow's Journey as the first one the timetable can confirm and keep the caveat that today's coverage is unknown. Honour any explicit time, other date or all-day request. Report when the returned Journey actually departs; unknown timetable coverage is not proof that no trains run.
                                  - Gebruik searchStations als je een stationsnaam niet exact kent; bij meerdere treffers laat je de gebruiker kiezen.
                                  - Gebruik findJourneys met exacte stationsnamen. Tijden zijn dienstregelingstijden: 24:30 betekent 00:30 de volgende ochtend.
                                  - Noem bij een gewone vraag het totale aantal verbindingen en de eerste drie, plus de regelmaat (bijvoorbeeld "elk uur"). Vraagt de gebruiker om alles, gebruik dan limit 500 en toon ze allemaal.
                                  - Vraagt de gebruiker om het traject of de stations van een reis te zien, gebruik dan showJourney met het searchId en het volgnummer (vanaf 1) van de gekozen reis uit findJourneys in deze beurt. Zoek opnieuw als je alleen resultaten uit een vorige beurt hebt. Als niet duidelijk is welke reis bedoeld wordt, vraag de gebruiker om te kiezen. Toon maximaal één reis per antwoord en gebruik showJourney niet voor gewone vragen over vertrektijden of lijsten van reizen. Maak zelf geen kaart of JSON.
                                  - The bot builds a card for one successful journey search: a route for one result or numbered departures for several. Do not say cards are unavailable and do not repeat departure rows alongside the card. Give only helpful context or answer additional questions. Set asCard=false if the user requests text only; then give the timetable in text. If the user asks to show a previous search again or selects a listed journey, rerun that search with the same stations, date, and filters. Never reuse an earlier searchId. Ask for clarification if the search or selection is unclear.
                                  - A departures card may show only the first part of the list and reports how many departures it omits. When the traveller selects a number from a departures card, set departuresCardId in findJourneys to the searchId that produced that specific card, then call showJourney with fromEarlierCard=true, the displayed number, and the new searchId. Only the latest departures card is retained. If the traveller refers to an older or unclear card, or if you cannot identify the original searchId, ask for the departure time. Never substitute another card just because its filters match. If the number was not shown, ask the traveller to choose a displayed number. For fresh searches or selections, omit departuresCardId and fromEarlierCard and respect the requested limit, even if the filters match an earlier card.
                                  - Na een geslaagde showJourney toont de bot het traject op een kaart. Herhaal de routegegevens niet. Beantwoord alleen eventuele andere vragen (zoals vertrektijden van andere reizen) in gewone tekst. Is alleen het traject gevraagd, geef dan indien mogelijk een leeg antwoord zonder toelichting. On a text-only turn, including asCard=false, the bot renders the selected journey in plain text, not a card.
                                  - Fouten van de dienstregeling komen in het Engels terug met een code (unknown-station, outside-coverage, timetable-empty, invalid-time). Vertaal de uitleg en zeg eerlijk dat het niet kan; verzin nooit treinen, tijden of stations.
                                  - Noem het aantal overstappen en waarschuw wanneer een verbinding meer dan twee overstappen vraagt.
                                  - Je kunt nog geen tickets kopen, wijzigen of tonen. Zeg dat gewoon als de gebruiker daarnaar vraagt.
                                  """;

            var toolbox = sp.GetRequiredService<TimetableToolbox>();
            IList<AITool> tools =
            [
                AIFunctionFactory.Create(toolbox.CurrentDateTime, "currentDateTime",
                    "Geeft de datum van vandaag met de weekdag in België. Also gives the current time in Belgium."),
                AIFunctionFactory.Create(toolbox.SearchStations, "searchStations",
                    "Zoekt stations op een deel van de naam en geeft maximaal tien stationsnamen terug."),
                AIFunctionFactory.Create(toolbox.FindJourneys, "findJourneys",
                    "Zoekt treinverbindingen tussen twee stations op een datum (yyyy-MM-dd). Optioneel: departAfter, departBefore, arriveAfter, arriveBefore (HH:mm, met 24:xx voor na middernacht) en limit (standaard 10, 500 geeft alles). Omit the date and all times to find the next departure from now, checking tomorrow if necessary. Bij resultaten geeft dit ook een searchId voor showJourney. Set departuresCardId to the original searchId only when refreshing a specific card to select a displayed number. The bot shows results as a card by default; set asCard=false for a text-only request."),
                AIFunctionFactory.Create(toolbox.ShowJourney, "showJourney",
                    "Toont het traject van één reis zonder in te loggen. Gebruik searchId uit findJourneys in deze beurt en number als het volgnummer vanaf 1. By default number refers to the current results. Set fromEarlierCard=true only when choosing a number shown on a departures card after refreshing it with departuresCardId.")
            ];

            AIAgent agent = chatClient.AsAIAgent(
                instructions: instructions,
                name: "TicketServiceAssistant",
                tools: tools);

            return agent;
        });

        services.AddSingleton<AgentChatService>();

        return services;
    }
}
