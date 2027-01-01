using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using TicketServiceBot.API.Models;
using TicketServiceBot.Core.Conversation;

namespace TicketServiceBot.API.Controllers;

[ApiController]
[Route("api/chat")]
public class ChatController(
    AgentChatService agentChatService,
    ILogger<ChatController> logger
) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Post(
        [Required(ErrorMessage = "De aanvraag is verplicht.")] ChatRequestDto request)
    {
        logger.LogInformation("chat request for session {SessionId}", request.SessionId);

        var botreply = await agentChatService.GetChatResponseAsync(request.SessionId, request.Message);

        var response = new ChatResponseDto
        {
            Reply = botreply
        };

        return Ok(response);
    }
}
