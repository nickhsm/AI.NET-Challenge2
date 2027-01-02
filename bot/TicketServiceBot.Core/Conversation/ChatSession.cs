using System.Text.Json;
using Microsoft.Agents.AI;
using TicketServiceBot.Core.Tools;

namespace TicketServiceBot.Core.Conversation;

internal sealed class ChatSession(AgentSession agentSession)
{
    public AgentSession AgentSession { get; private set; } = agentSession;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public DemoAccount? Account { get; private set; }
    public Guid? AccountId => Account?.Id;
    public bool AwaitingEmail { get; set; }
    public bool SignInRequired => AwaitingEmail && Account is null;
    public PendingAction? PendingAction { get; set; }
    public TicketPurchase? PurchaseProposal { get; set; }
    public TicketPurchase? PurchaseAwaitingSignIn { get; set; }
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

    public void SelectAccount(DemoAccount? account)
    {
        if (AccountId != account?.Id)
        {
            TicketChange = null;
            TicketChangeReply = null;
            InvalidateTicketList();
        }
        Account = account;
    }

    public void ClearPendingInteraction()
    {
        AwaitingEmail = false;
        PendingAction = null;
        PurchaseProposal = null;
        PurchaseAwaitingSignIn = null;
        TicketChange = null;
        Timetable.DisplayedTicket = null;
    }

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
        SelectAccount(null);
        ClearPendingInteraction();
        TicketListRequested = false;
        TicketListOffset = 0;
        InvalidateTicketList();
        TicketListTextOnly = false;
        PurchaseTextOnly = false;
        TicketChangeReply = null;
    }
}

internal sealed record DemoAccount(Guid Id, string Email);
internal sealed record PendingAction(string ToolName, JsonElement Arguments, bool OutcomeUnknown = false, bool TextOnly = false);
