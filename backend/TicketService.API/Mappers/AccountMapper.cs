using TicketService.Contracts.Accounts;
using TicketService.Domain.Entities;

namespace TicketService.API.Mappers;

public static class AccountMapper
{
    public static LoginResponse ToLoginResponse(this Account account) => new(account.Id, account.Email);
}
