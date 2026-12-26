using Microsoft.EntityFrameworkCore;
using TicketService.Domain.Entities;

namespace TicketService.Infrastructure.DbContexts;

public class TicketServiceDbContext(DbContextOptions<TicketServiceDbContext> options) : DbContext(options)
{
    public DbSet<Station> Stations => Set<Station>();
    public DbSet<Platform> Platforms => Set<Platform>();
    public DbSet<Route> Routes => Set<Route>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<ServiceDate> ServiceDates => Set<ServiceDate>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<StopTime> StopTimes => Set<StopTime>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Station>(e =>
        {
            e.ToTable("Stations");
            e.HasIndex(s => s.GtfsStopId).IsUnique();
        });

        modelBuilder.Entity<Platform>(e =>
        {
            e.ToTable("Platforms");
            e.HasIndex(p => p.GtfsStopId).IsUnique();
            e.HasIndex(p => p.StationId);
            e.HasOne<Station>().WithMany().HasForeignKey(p => p.StationId);
        });

        modelBuilder.Entity<Route>(e =>
        {
            e.ToTable("Routes");
            e.HasIndex(r => r.GtfsRouteId).IsUnique();
        });

        modelBuilder.Entity<Service>(e =>
        {
            e.ToTable("Services");
            e.HasIndex(s => s.GtfsServiceId).IsUnique();
        });

        modelBuilder.Entity<ServiceDate>(e =>
        {
            e.ToTable("ServiceDates");
            e.HasKey(sd => new { sd.ServiceId, sd.Date });
            e.HasIndex(sd => sd.Date);
            e.HasOne<Service>().WithMany().HasForeignKey(sd => sd.ServiceId);
        });

        modelBuilder.Entity<Trip>(e =>
        {
            e.ToTable("Trips");
            e.HasIndex(t => t.GtfsTripId).IsUnique();
            e.HasIndex(t => t.RouteId);
            e.HasIndex(t => t.ServiceId);
            e.HasOne<Route>().WithMany().HasForeignKey(t => t.RouteId);
            e.HasOne<Service>().WithMany().HasForeignKey(t => t.ServiceId);
        });

        modelBuilder.Entity<StopTime>(e =>
        {
            e.ToTable("StopTimes");
            e.HasIndex(st => new { st.TripId, st.StopSequence }).IsUnique();
            e.HasIndex(st => new { st.PlatformId, st.DepartureTime });
            e.HasOne<Trip>().WithMany().HasForeignKey(st => st.TripId);
            e.HasOne<Platform>().WithMany().HasForeignKey(st => st.PlatformId);
        });

        modelBuilder.Entity<Transfer>(e =>
        {
            e.ToTable("Transfers");
            e.HasKey(t => new { t.FromPlatformId, t.ToPlatformId });
            e.HasIndex(t => t.ToPlatformId);
            e.HasOne<Platform>().WithMany().HasForeignKey(t => t.FromPlatformId);
            e.HasOne<Platform>().WithMany().HasForeignKey(t => t.ToPlatformId);
        });

        modelBuilder.Entity<Account>(e =>
        {
            e.ToTable("Accounts");
            e.HasIndex(a => a.Email).IsUnique();
        });

        modelBuilder.Entity<Ticket>(e =>
        {
            e.ToTable("Tickets");
            // Station names are snapshots: the timetable reseed replaces its station rows.
            e.HasOne<Account>().WithMany().HasForeignKey(ticket => ticket.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(ticket => new { ticket.AccountId, ticket.OperationId }).IsUnique();
        });
    }
}
