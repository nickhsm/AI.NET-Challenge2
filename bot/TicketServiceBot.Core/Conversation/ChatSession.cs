using System.Text.Json;
using Microsoft.Agents.AI;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core.Conversation;

internal sealed class ChatSession(AgentSession agentSession)
{
    public AgentSession AgentSession { get; private set; } = agentSession;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public Guid? AccountId { get; set; }
    public bool AwaitingEmail { get; set; }
    public PendingAction? PendingAction { get; set; }
    public TicketPurchase? PurchaseProposal { get; set; }
    public Guid? PurchaseApprovalAccount { get; set; }
    public PurchaseDraft? UnofferedPurchase { get; set; }
    public TicketChangeState? TicketChange { get; set; }
    public string? TicketChangeReply { get; set; }
    public bool TicketListRequested { get; set; }
    public int TicketListOffset { get; set; }
    public int? TicketListNextOffset { get; set; }
    public string? TicketListSnapshot { get; set; }
    public Guid? TicketListAccount { get; set; }
    public Dictionary<int, ChangeTicket> TicketReferences { get; } = [];
    public bool TicketListTextOnly { get; set; }
    public bool PurchaseTextOnly { get; set; }
    // Keep the original operation ID available for $retry after a chat reset.
    // shortcut: unresolved purchases live in the chat session, move to durable storage if retries must survive a restart.
    public Dictionary<Guid, PendingAction> UnresolvedPurchases { get; } = [];
    public TimetableSessionState Timetable { get; private set; } = new();

    public void InvalidateTicketList()
    {
        TicketListSnapshot = null;
        TicketListAccount = null;
        TicketReferences.Clear();
        TicketListNextOffset = null;
    }

    public void Reset(AgentSession newAgentSession)
    {
        AgentSession = newAgentSession;
        Timetable = new TimetableSessionState();
        AccountId = null;
        AwaitingEmail = false;
        PendingAction = null;
        PurchaseProposal = null;
        PurchaseApprovalAccount = null;
        UnofferedPurchase = null;
        TicketListRequested = false;
        TicketListOffset = 0;
        InvalidateTicketList();
        TicketListTextOnly = false;
        PurchaseTextOnly = false;
        TicketChange = null;
        TicketChangeReply = null;
    }
}

internal sealed record PurchaseDraft(string Request, DateOnly? Date, TimeWindow? Window,
    bool NeedsDateClarification, string? TimePrompt, bool RequestSkipped,
    (TicketPurchase Ticket, PurchaseReply Kind)? Revision = null);

internal sealed record PendingAction(string ToolName, JsonElement Arguments, bool OutcomeUnknown = false, bool TextOnly = false);
