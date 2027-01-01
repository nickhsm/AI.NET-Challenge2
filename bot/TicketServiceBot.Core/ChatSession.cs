using System.Text.Json;
using Microsoft.Agents.AI;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core;

internal sealed class ChatSession(AgentSession agentSession)
{
    public AgentSession AgentSession { get; private set; } = agentSession;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public DemoAccount? Account { get; private set; }
    public Guid? AccountId => Account?.Id;
    public bool AwaitingEmail { get; set; }
    public PendingAction? PendingAction { get; set; }
    public TicketPurchase? PurchaseProposal { get; set; }
    public TicketChangeState? TicketChange { get; set; }
    public string? TicketChangeReply { get; set; }
    public bool TicketListRequested { get; set; }
    // Keep the original operation ID available for $retry after a chat reset.
    // shortcut: unresolved purchases live in the chat session, move to durable storage if retries must survive a restart.
    public Dictionary<Guid, PendingAction> UnresolvedPurchases { get; } = [];
    public TimetableSessionState Timetable { get; private set; } = new();

    public void SelectAccount(DemoAccount? account)
    {
        if (AccountId != account?.Id)
        {
            TicketChange = null;
            TicketChangeReply = null;
        }
        Account = account;
    }

    public void Reset(AgentSession newAgentSession)
    {
        AgentSession = newAgentSession;
        Timetable = new TimetableSessionState();
        SelectAccount(null);
        AwaitingEmail = false;
        PendingAction = null;
        PurchaseProposal = null;
        TicketListRequested = false;
        TicketChange = null;
        TicketChangeReply = null;
    }
}

internal sealed record DemoAccount(Guid Id, string Email);
internal sealed record PendingAction(string ToolName, JsonElement Arguments, bool OutcomeUnknown = false);
