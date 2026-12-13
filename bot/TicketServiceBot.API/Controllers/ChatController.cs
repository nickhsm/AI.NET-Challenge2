using Microsoft.AspNetCore.Mvc;
using TicketServiceBot.API.Models;
using TicketServiceBot.Core;

namespace TicketServiceBot.API.Controllers;

[ApiController]
[Route("api/chat")]
public class ChatController(
    AgentChatService agentChatService,
    ILogger<ChatController> logger
) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Post(ChatRequestDto request)
    {
        logger.LogInformation("chat request for session {SessionId}: {Message}", request.SessionId, request.Message);

        var botreply = await agentChatService.GetChatResponseAsync(request.SessionId, request.Message);

        var response = new ChatResponseDto
        {
            Reply = botreply
        };

        return Ok(response);
    }
}