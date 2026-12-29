using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Infrastructure.DbContexts;

namespace TicketService.Tests;

/// <summary>
/// Creates and migrates a throwaway database next to the configured one, so running the tests
/// never touches a seeded development timetable.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private string _connectionString = "";

    public TicketServiceDbContext Context { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _connectionString = await EnsureDatabaseAsync();
        Context = NewContext();
        await Context.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await Context.DisposeAsync();

    public TicketServiceDbContext NewContext() =>
        new(new DbContextOptionsBuilder<TicketServiceDbContext>().UseNpgsql(_connectionString).Options);

    public async Task ResetAsync()
    {
        Context.ChangeTracker.Clear();
        await Context.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"StopTimes\", \"ServiceDates\", \"Transfers\", \"Trips\", \"Services\", \"Platforms\", \"Routes\", \"Stations\", \"Accounts\", \"Tickets\" RESTART IDENTITY RESTRICT");
    }

    private static async Task<string> EnsureDatabaseAsync()
    {
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Test")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Port=5432;Database=ticketservice;Username=postgres;Password=postgres";

        var builder = new NpgsqlConnectionStringBuilder(configured);
        if (Environment.GetEnvironmentVariable("ConnectionStrings__Test") is null)
            builder.Database = $"{builder.Database}_tests";

        var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync();

        await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
        exists.Parameters.AddWithValue("name", builder.Database!);
        if (await exists.ExecuteScalarAsync() is null)
            await new NpgsqlCommand($"CREATE DATABASE \"{builder.Database}\"", connection).ExecuteNonQueryAsync();

        return builder.ConnectionString;
    }
}
