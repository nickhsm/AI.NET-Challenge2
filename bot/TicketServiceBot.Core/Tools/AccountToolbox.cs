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

    public sealed record LoginResult(LoginStatus Status, Guid? AccountId = null);

    public async Task<LoginResult> LoginAsync(string email, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("api/accounts/login", new { email }, cancellationToken);

            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
                return new LoginResult(LoginStatus.InvalidEmail);

            if (!response.IsSuccessStatusCode)
                return new LoginResult(LoginStatus.Failed);

            var body = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken);
            return body?.AccountId is Guid accountId
                ? new LoginResult(LoginStatus.Success, accountId)
                : new LoginResult(LoginStatus.Failed);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new LoginResult(LoginStatus.Failed);
        }
    }

    private sealed record LoginResponse(Guid? AccountId);
}
