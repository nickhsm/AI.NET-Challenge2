using System.Collections.Concurrent;
using Microsoft.Agents.AI;

namespace TicketServiceBot.Core;

public class AgentChatService
{
    private readonly AIAgent _agent;

    private ConcurrentDictionary<string, AgentSession> _sessions = new();

    public AgentChatService(AIAgent agent)
    {
        _agent = agent;
    }

    public async Task<string> GetChatResponseAsync(
        string sessionId,
        string userInput)
    {
        AgentSession session;

        if (_sessions.ContainsKey(sessionId))
        {
            session = _sessions[sessionId];
        }
        else
        {
            session = await _agent.CreateSessionAsync();
            _sessions[sessionId] = session;
        }

        var response = await _agent.RunAsync(
            userInput, session);

        return response.Text;
    }
}
