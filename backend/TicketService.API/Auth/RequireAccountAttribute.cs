using Microsoft.AspNetCore.Mvc;

namespace TicketService.API.Auth;

/// <summary>Validates <c>Authorization: Bearer &lt;accountId&gt;</c> and exposes the account in <see cref="AccountFilter.AccountItemKey"/>.</summary>
public sealed class RequireAccountAttribute() : TypeFilterAttribute(typeof(AccountFilter));
