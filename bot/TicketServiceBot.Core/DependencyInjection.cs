using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;

namespace TicketServiceBot.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddTicketServiceChatbot(
        this IServiceCollection services)
    {
        services.AddSingleton<AIAgent>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();

            var apiKey = config["OpenAI:ApiKey"]
                         ?? throw new InvalidOperationException(
                             "OpenAI:ApiKey is not configured. Set it with 'dotnet user-secrets set OpenAI:ApiKey <key>'.");

            var client = new OpenAIClient(apiKey);

            IChatClient chatClient = client
                .GetChatClient("gpt-4o-mini")
                .AsIChatClient();

            string instructions = """
                                  Je bent de virtuele assistent van TicketService, een dienst die mensen helpt met het kopen en wijzigen van treintickets in België.

                                  - Antwoord altijd in het Nederlands, ook als de gebruiker een andere taal gebruikt.
                                  - Je kunt nog geen dienstregelingen, stations of tickets opzoeken. Zeg dat gewoon als de gebruiker daarnaar vraagt.
                                  - Antwoord in gewone tekst (geen JSON).
                                  """;

            AIAgent agent = chatClient.AsAIAgent(
                instructions: instructions,
                name: "TicketServiceAssistant");

            return agent;
        });

        services.AddSingleton<AgentChatService>();

        return services;
    }
}
