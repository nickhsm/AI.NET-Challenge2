using System.Text.Json;
using Microsoft.Agents.AI;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

internal sealed class ChatSession(AgentSession agentSession)
{
    public AgentSession AgentSession { get; } = agentSession;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public Guid? AccountId { get; set; }
    public bool AwaitingEmail { get; set; }
    public PendingAction? PendingAction { get; set; }
    public TicketPurchase? PurchaseProposal { get; set; }
    public TicketChangeState? TicketChange { get; set; }
    public string? TicketChangeReply { get; set; }
    // shortcut: unresolved purchases live in the chat session, move to durable storage if retries must survive a restart.
    public Dictionary<Guid, PendingAction> UnresolvedPurchases { get; } = [];
    public TimetableSessionState Timetable { get; } = new();
}

internal sealed record PendingAction(string ToolName, JsonElement Arguments, bool OutcomeUnknown = false);
