using System.ComponentModel.DataAnnotations;

namespace TicketServiceBot.API.Models;

public class ChatRequestDto
{
    [Required(ErrorMessage = "Een sessie-ID is verplicht.")]
    public string SessionId { get; set; }
    [Required(ErrorMessage = "Een bericht is verplicht.")]
    public string Message { get; set; }
}
