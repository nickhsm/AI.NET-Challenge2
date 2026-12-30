using Microsoft.EntityFrameworkCore;
using TicketService.API.StationPhotos;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Repositories;
using TicketService.Infrastructure.Seeder;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContext<TicketServiceDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddSingleton<StationPhotoCatalog>();
builder.Services.AddScoped<GtfsSeeder>();
builder.Services.AddScoped<ITimetableRepository, TimetableRepository>();
builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<ITicketRepository, TicketRepository>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.MapControllers();

app.Run();

// Let WebApplicationFactory<Program> start the API in integration tests.
public partial class Program;
