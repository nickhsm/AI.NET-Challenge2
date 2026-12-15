using TicketService.Contracts.Accounts;
using TicketService.Domain.Entities;

namespace TicketService.API.Mappers;

public static class AccountMapper
{
    public static LoginResponseDto ToLoginResponseDto(this Account account) => new(account.Id, account.Email);
}
