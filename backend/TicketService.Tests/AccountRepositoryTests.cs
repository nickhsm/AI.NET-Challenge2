using Microsoft.EntityFrameworkCore;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Repositories;

namespace TicketService.Tests;

public class AccountRepositoryTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [Fact]
    public async Task Login_CreatesAnAccountOnTheFirstCall()
    {
        await database.ResetAsync();

        var account = await Repository().LoginAsync("user@example.com");

        Assert.Equal(7, account.Id.Version);
        Assert.Equal("user@example.com", account.Email);
        Assert.NotEqual(default, account.CreatedAt);
        Assert.Equal(1, await database.Context.Accounts.CountAsync());
    }

    [Fact]
    public async Task Login_ReusesTheAccountForTheSameEmailRegardlessOfCaseAndWhitespace()
    {
        await database.ResetAsync();

        var first = await Repository().LoginAsync("user@example.com");
        var second = await Repository().LoginAsync("  User@Example.COM  ");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("user@example.com", second.Email);
        Assert.Equal(1, await database.Context.Accounts.CountAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-at-sign")]
    [InlineData("a@@example.com")]
    [InlineData("@example.com")]
    [InlineData("user@example")]
    [InlineData("user name@example.com")]
    [InlineData("user@example.")]
    [InlineData("user@.com")]
    public async Task Login_RejectsAMalformedEmailWithoutCreatingAnAccount(string email)
    {
        await database.ResetAsync();

        await Assert.ThrowsAsync<InvalidEmailException>(() => Repository().LoginAsync(email));
        Assert.Equal(0, await database.Context.Accounts.CountAsync());
    }

    [Fact]
    public async Task Login_RejectsAnOverlongEmailWithoutCreatingAnAccount()
    {
        await database.ResetAsync();
        var email = $"{new string('a', 243)}@example.com";

        await Assert.ThrowsAsync<InvalidEmailException>(() => Repository().LoginAsync(email));
        Assert.Equal(0, await database.Context.Accounts.CountAsync());
    }

    [Fact]
    public async Task FindById_ReturnsTheStoredAccountOrNull()
    {
        await database.ResetAsync();
        var account = await Repository().LoginAsync("user@example.com");

        var found = await Repository().FindByIdAsync(account.Id);
        var missing = await Repository().FindByIdAsync(Guid.CreateVersion7());

        Assert.Equal(account.Id, found?.Id);
        Assert.Null(missing);
    }

    private AccountRepository Repository() => new(database.Context);
}
