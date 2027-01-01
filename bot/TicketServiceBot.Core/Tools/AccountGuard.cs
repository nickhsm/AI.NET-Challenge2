using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace TicketServiceBot.Core.Tools;

public sealed class AccountGuard(HttpClient http)
{
    private readonly AsyncLocal<ChatSession?> _session = new();
    private readonly Dictionary<string, Func<JsonElement, HttpRequestMessage>> _tools = [];
    internal ChatSession Session => _session.Value ?? throw new InvalidOperationException("Account-bound tools require a chat session.");

    public void RegisterAccountTool(string name, Func<JsonElement, HttpRequestMessage> createRequest) =>
        _tools[name] = createRequest;

    internal IDisposable UseSession(ChatSession session)
    {
        var previous = _session.Value;
        _session.Value = session;
        return new SessionScope(this, previous);
    }

    internal void RequestTicketList()
    {
        var session = _session.Value ?? throw new InvalidOperationException("Account-bound tools require a chat session.");
        session.TicketListSnapshot = null;
        session.TicketListAccount = null;
        session.TicketReferences.Clear();
        session.TicketListNextOffset = null;
        session.TicketListRequested = true;
    }

    public async Task<ToolResult> CallAsync(string toolName, JsonElement arguments, CancellationToken cancellationToken = default)
    {
        var session = _session.Value ?? throw new InvalidOperationException("Account-bound tools require a chat session.");

        if (session.AccountId is not Guid accountId)
        {
            SavePending(session, toolName, arguments);
            return new ToolResult(false, AgentChatService.LoginPrompt);
        }

        using var request = _tools[toolName](arguments);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountId.ToString());

        // This call supersedes any earlier pending action; a 401 must save this one.
        session.PendingAction = null;
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized && IsRejectedAccount(body))
        {
            session.AccountId = null;
            session.TicketListSnapshot = null;
            session.TicketListAccount = null;
            session.TicketReferences.Clear();
            session.TicketListNextOffset = null;
            SavePending(session, toolName, arguments);
            return new ToolResult(false, AgentChatService.LoginPrompt);
        }

        session.PendingAction = null;
        return new ToolResult(response.IsSuccessStatusCode, body, response.StatusCode);
    }

    private static void SavePending(ChatSession session, string toolName, JsonElement arguments)
    {
        if (session.PendingAction is null or { OutcomeUnknown: true })
            session.PendingAction = new PendingAction(toolName, arguments.Clone());
        session.AwaitingEmail = true;
    }

    private static bool IsRejectedAccount(string body)
    {
        try
        {
            var problem = JsonSerializer.Deserialize<ProblemResponse>(body, JsonSerializerOptions.Web);
            return problem?.Title is "account-required" or "unknown-account";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public sealed record ToolResult(bool IsSuccess, string Payload, HttpStatusCode? StatusCode = null)
    {
        public string Body => !IsSuccess && StatusCode is { } status ? $"HTTP {(int)status}: {Payload}" : Payload;
    }

    private sealed record ProblemResponse(string? Title);

    private sealed class SessionScope(AccountGuard guard, ChatSession? previous) : IDisposable
    {
        public void Dispose() => guard._session.Value = previous;
    }
}
