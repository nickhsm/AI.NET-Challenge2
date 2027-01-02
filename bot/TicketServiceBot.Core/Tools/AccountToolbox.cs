using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TicketServiceBot.Core.Tools;

public class AccountToolbox(HttpClient http)
{
    public enum LoginStatus
    {
        Success,
        InvalidEmail,
        Failed
    }

    public sealed record LoginResult(LoginStatus Status, Guid? AccountId = null, string? Email = null);

    public async Task<LoginResult> LoginAsync(string email, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("api/accounts/login", new { email }, cancellationToken);

            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(cancellationToken);
                return problem?.Title == "invalid-email"
                    ? new LoginResult(LoginStatus.InvalidEmail)
                    : new LoginResult(LoginStatus.Failed);
            }

            if (!response.IsSuccessStatusCode)
                return new LoginResult(LoginStatus.Failed);

            var body = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken);
            return body is { AccountId: { } accountId, Email: { Length: > 0 } } && accountId != Guid.Empty
                ? new LoginResult(LoginStatus.Success, accountId, body.Email)
                : new LoginResult(LoginStatus.Failed);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new LoginResult(LoginStatus.Failed);
        }
    }

    private sealed record LoginResponse(Guid? AccountId, string? Email);

    private sealed record ProblemResponse(string? Title);
}
